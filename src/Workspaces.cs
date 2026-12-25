using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;

namespace ProjectTabs
{
    public enum ProjectState { Active, Archived }

    public sealed class PaneLayout
    {
        public bool Split { get; set; }
        public List<string> Order { get; set; }
        public List<string> Hidden { get; set; }
        public List<double> Widths { get; set; }
        public List<double> Heights { get; set; }

        public PaneLayout()
        {
            Order = new List<string>();
            Hidden = new List<string>();
            Widths = new List<double>();
            Heights = new List<double>();
        }

        internal PaneLayout Copy()
        {
            return new PaneLayout { Split = Split, Order = Order.ToList(),
                Hidden = Hidden.ToList(), Widths = Widths.ToList(), Heights = Heights.ToList() };
        }
    }

    public sealed class Workspace
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public ProjectState State { get; set; }
        [XmlIgnore] public bool Archived
        {
            get { return State == ProjectState.Archived; }
            set { State = value ? ProjectState.Archived : ProjectState.Active; }
        }
        public DateTime LastUsedUtc { get; set; }
        public int SelectedIndex { get; set; }
        public PaneLayout Layout { get; set; }
        public List<string> Roots { get; set; }
        public List<string> Tabs { get; set; }
        // 仅用于导入 v1。数组可区分缺失字段与空列表。
        [XmlArray("Paths")] public string[] LegacyPaths { get; set; }
        [XmlElement("Archived")] public bool LegacyArchived { get { return Archived; } set { Archived = value; } }
        public bool ShouldSerializeLegacyArchived() { return false; }
    }

    public sealed class WorkspaceSettings
    {
        public string SwitcherHotkey { get; set; }
        public bool TrayHintSeen { get; set; }
        public bool RunInTray { get; set; }

        public WorkspaceSettings()
        {
            SwitcherHotkey = "Ctrl+Alt+Space";
            RunInTray = true;
        }
    }

    public sealed class WorkspaceData
    {
        public WorkspaceSettings Settings { get; set; }
        public string CurrentProjectId { get; set; }
        public List<Workspace> Workspaces { get; set; }

        public WorkspaceData()
        {
            Settings = new WorkspaceSettings();
            Workspaces = new List<Workspace>();
        }
    }

    // 读写 workspaces.xml。所有写操作串行化(lock),写盘走"临时文件 + 原子替换"。
    internal sealed class WorkspacesStore
    {
        private readonly string path;
        private readonly object gate = new object();
        private readonly XmlSerializer serializer = new XmlSerializer(typeof(WorkspaceData));
        private WorkspaceData data;
        private WorkspaceData committed;
        private bool readFailed, migrate;

        private static WorkspaceSettings CopySettings(WorkspaceSettings value)
        {
            return new WorkspaceSettings { RunInTray = value.RunInTray, SwitcherHotkey = value.SwitcherHotkey,
                TrayHintSeen = value.TrayHintSeen };
        }

        private WorkspaceData CopyData()
        {
            return new WorkspaceData { CurrentProjectId = data.CurrentProjectId, Settings = CopySettings(data.Settings),
                Workspaces = data.Workspaces.Select(CloneWorkspace).ToList() };
        }

        internal WorkspacesStore(string filePath)
        {
            path = filePath;
            data = Load();
            EnsureCurrent();
            committed = CopyData();
        }

        // 旧版没有当前项目标记。仅在标记失效时按最近使用补选，后台快照不切换项目。
        private void EnsureCurrent()
        {
            if (data.Workspaces.Any(w => w.Id == data.CurrentProjectId && !w.Archived)) return;
            data.CurrentProjectId = data.Workspaces.Where(w => !w.Archived)
                .OrderByDescending(w => w.LastUsedUtc).Select(w => w.Id).FirstOrDefault();
        }

        internal string CurrentProjectId
        {
            get { lock (gate) return data.CurrentProjectId; }
        }

        internal IList<Workspace> All
        {
            get { lock (gate) return data.Workspaces.Select(CloneWorkspace).ToList(); }
        }

        internal WorkspaceSettings Settings
        {
            get { lock (gate) return CopySettings(data.Settings); }
        }

        internal Workspace Find(string id)
        {
            lock (gate)
            {
                var hit = data.Workspaces.FirstOrDefault(w => w.Id == id);
                return hit == null ? null : CloneWorkspace(hit);
            }
        }

        // 返回名称冲突的已有项目(忽略大小写、首尾空格),没有则返回 null。
        internal Workspace FindByName(string name)
        {
            var key = (name ?? string.Empty).Trim();
            lock (gate)
            {
                var hit = data.Workspaces.FirstOrDefault(w => string.Equals(w.Name, key, StringComparison.OrdinalIgnoreCase));
                return hit == null ? null : CloneWorkspace(hit);
            }
        }

        // 新建项目。名称重复时抛 InvalidOperationException,由调用方提示"覆盖/改名/取消"。
        internal Workspace Create(string name, IEnumerable<string> paths, int selectedIndex)
        {
            var key = ValidateName(name);
            lock (gate)
            {
                if (data.Workspaces.Any(w => string.Equals(w.Name, key, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("已存在同名项目：" + key);
                var created = new Workspace
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = key,
                    LastUsedUtc = DateTime.UtcNow,
                    SelectedIndex = selectedIndex,
                    Tabs = Clean(paths)
                };
                created.Roots = created.Tabs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                data.Workspaces.Add(created);
                data.CurrentProjectId = created.Id;
                SaveLocked();
                return CloneWorkspace(created);
            }
        }

        // 用新的标签状态覆盖已有项目的内容(用于"更新项目快照")。
        internal void UpdateSnapshot(string id, IEnumerable<string> paths, int selectedIndex)
        {
            lock (gate)
            {
                var target = RequireLocked(id);
                var next = Clean(paths);
                if (target.SelectedIndex == selectedIndex && target.Tabs.SequenceEqual(next)) return;
                target.Tabs = next;
                target.SelectedIndex = selectedIndex;
                SaveLocked();
            }
        }

        internal void SaveLayout(string id, PaneLayout layout)
        {
            lock (gate)
            {
                RequireLocked(id).Layout = layout.Copy();
                SaveLocked();
            }
        }

        internal void ChangeRoots(string id, IEnumerable<string> additions, string remove = null)
        {
            lock (gate)
            {
                var roots = RequireLocked(id).Roots;
                if (remove != null)
                {
                    roots.Remove(remove);
                    var layout = RequireLocked(id).Layout;
                    if (layout != null) { layout.Order.Remove(remove); layout.Hidden.Remove(remove); }
                }
                foreach (var folder in Clean(additions))
                    if (!roots.Any(p => string.Equals(p.TrimEnd(Path.DirectorySeparatorChar),
                        folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))) roots.Add(folder);
                SaveLocked();
            }
        }

        internal void Rename(string id, string name)
        {
            var key = ValidateName(name);
            lock (gate)
            {
                var target = RequireLocked(id);
                if (data.Workspaces.Any(w => w.Id != id && string.Equals(w.Name, key, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("已存在同名项目：" + key);
                target.Name = key;
                SaveLocked();
            }
        }

        internal void MarkUsed(string id)
        {
            lock (gate)
            {
                var target = data.Workspaces.FirstOrDefault(w => w.Id == id);
                if (target == null) return;
                data.CurrentProjectId = id;
                target.Archived = false;
                target.LastUsedUtc = DateTime.UtcNow;
                SaveLocked();
            }
        }

        internal void ReorderRoots(string projectId, string[] order)
        {
            lock (gate)
            {
                var project = RequireLocked(projectId);
                ValidateOrder(project.Roots, order);
                if (project.Roots.SequenceEqual(order)) return;
                project.Roots = order.ToList();
                if (project.Layout != null) project.Layout.Order.Clear();
                SaveLocked();
            }
        }

        internal void ReorderHistory(string currentId, string[] order)
        {
            lock (gate)
            {
                var history = data.Workspaces.Where(project => project.Id != currentId).ToList();
                ValidateOrder(history.Select(project => project.Id), order);
                if (history.Select(project => project.Id).SequenceEqual(order)) return;
                var byId = history.ToDictionary(project => project.Id);
                int index = 0;
                for (int i = 0; i < data.Workspaces.Count; i++)
                    if (data.Workspaces[i].Id != currentId) data.Workspaces[i] = byId[order[index++]];
                SaveLocked();
            }
        }

        private static void ValidateOrder(IEnumerable<string> current, string[] order)
        {
            if (!current.OrderBy(value => value, StringComparer.Ordinal)
                .SequenceEqual(order.OrderBy(value => value, StringComparer.Ordinal)))
                throw new InvalidOperationException("清单已变化，请重新打开排序窗口。");
        }

        internal void SetArchived(string id, bool archived)
        {
            lock (gate)
            {
                RequireLocked(id).Archived = archived;
                if (archived) EnsureCurrent();
                else if (data.CurrentProjectId == null) data.CurrentProjectId = id;
                SaveLocked();
            }
        }

        // 只删除记录。磁盘上的任何文件夹都不被触碰。
        internal void Delete(string id)
        {
            lock (gate)
            {
                var target = RequireLocked(id);
                data.Workspaces.Remove(target);
                EnsureCurrent();
                SaveLocked();
            }
        }

        internal void SaveSettings(WorkspaceSettings settings)
        {
            lock (gate)
            {
                data.Settings = CopySettings(settings ?? new WorkspaceSettings());
                SaveLocked();
            }
        }

        private Workspace RequireLocked(string id)
        {
            var target = data.Workspaces.FirstOrDefault(w => w.Id == id);
            if (target == null) throw new InvalidOperationException("项目不存在，可能已被删除。");
            return target;
        }

        internal static string ValidateName(string name)
        {
            var key = (name ?? string.Empty).Trim();
            if (key.Length == 0) throw new ArgumentException("项目名称不能为空。");
            if (key.Length > 60) throw new ArgumentException("项目名称不能超过 60 个字符。");
            if (key.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("项目名称不能包含 \\ / : * ? \" < > | 等字符。");
            return key;
        }

        // 仅去掉空路径,保持原有顺序。路径是否存在不在这里判断,恢复时再显示"缺失"标签。
        private static List<string> Clean(IEnumerable<string> paths)
        {
            
            var result = new List<string>();
            if (paths == null) return result;
            foreach (var raw in paths)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var path = raw.Trim();
                result.Add(path);
            }
            return result;
        }

        private static Workspace CloneWorkspace(Workspace source)
        {
            return new Workspace
            {
                Layout = source.Layout == null ? null : source.Layout.Copy(),
                Id = source.Id,
                Name = source.Name,
                Archived = source.Archived,
                LastUsedUtc = source.LastUsedUtc,
                SelectedIndex = source.SelectedIndex,
                Roots = new List<string>(source.Roots), Tabs = new List<string>(source.Tabs)
            };
        }

        private WorkspaceData Load()
        {
            if (!File.Exists(path)) return new WorkspaceData();
            try
            {
                using (var reader = XmlReader.Create(path, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024
                }))
                {
                    var loaded = (WorkspaceData)serializer.Deserialize(reader);
                    migrate = loaded != null && loaded.Workspaces != null && loaded.Workspaces.Any(w => w != null && w.LegacyPaths != null);
                    return Normalize(loaded);
                }
            }
            catch (InvalidOperationException) { return QuarantineAndReset(); }
            catch (XmlException) { return QuarantineAndReset(); }
            catch (IOException) { readFailed = true; return new WorkspaceData(); }
            catch (UnauthorizedAccessException) { readFailed = true; return new WorkspaceData(); }
        }

        // 文件损坏时不直接覆盖:改名为 .bad 保留,方便手工找回。
        private WorkspaceData QuarantineAndReset()
        {
            try
            {
                var backup = path + "." + DateTime.Now.ToString("yyyyMMddHHmmss") + ".bad";
                File.Move(path, backup);
            }
            catch (IOException) { readFailed = true; }
            catch (UnauthorizedAccessException) { readFailed = true; }
            return new WorkspaceData();
        }

        private static WorkspaceData Normalize(WorkspaceData loaded)
        {
            if (loaded == null) return new WorkspaceData();
            if (loaded.Settings == null) loaded.Settings = new WorkspaceSettings();
            if (loaded.Workspaces == null) loaded.Workspaces = new List<Workspace>();
            loaded.Workspaces.RemoveAll(w => w == null || string.IsNullOrEmpty(w.Id) || string.IsNullOrEmpty(w.Name));
            foreach (var workspace in loaded.Workspaces)
            {
                if (workspace.LegacyPaths != null)
                {
                    workspace.Roots = Clean(workspace.LegacyPaths);
                    workspace.Tabs = Clean(workspace.LegacyPaths);
                    workspace.LegacyPaths = null;
                }
                workspace.Roots = Clean(workspace.Roots);
                workspace.Tabs = Clean(workspace.Tabs);
                if (workspace.SelectedIndex < 0 || workspace.SelectedIndex >= workspace.Tabs.Count)
                    workspace.SelectedIndex = 0;
            }
            return loaded;
        }

        // 调用方必须持有 gate。临时文件 + File.Replace,与 SessionStore 相同的原子写法。
        private void SaveLocked()
        {
            try
            {
                if (readFailed) throw new IOException("项目文件读取失败，请检查权限后重启。");
                if (migrate && !File.Exists(path + ".v1.bak")) File.Copy(path, path + ".v1.bak");
                WriteData();
                migrate = false;
                committed = CopyData();
            }
            catch
            {
                data = committed;
                committed = CopyData();
                throw;
            }
        }

        private void WriteData()
        {
            var parent = Path.GetDirectoryName(path);
            Directory.CreateDirectory(parent);
            var temporary = Path.Combine(parent, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var output = File.Create(temporary))
                {
                    serializer.Serialize(output, data);
                    output.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
