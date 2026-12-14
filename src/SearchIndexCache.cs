using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;

namespace ProjectTabs
{
    internal sealed class SearchIndexCache
    {
        private const int Format = 0x50544901;
        private const int BufferSize = 256 * 1024;
        private static readonly object CommitLock = new object();
        private static string memorySignature;
        private static SearchIndex memoryIndex;
        private readonly string path;

        internal SearchIndexCache(string path) { this.path = path; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volume, int capacity);

        private static string VolumeSignature(IEnumerable<string> roots)
        {
            var signature = new StringBuilder();
            var volume = new StringBuilder(50);
            foreach (var root in roots)
            {
                volume.Clear();
                if (!GetVolumeNameForVolumeMountPointW(root, volume, volume.Capacity)) return null;
                signature.Append(root).Append(volume).Append('\n');
            }
            return signature.ToString();
        }

        internal static SearchIndex OpenOrBuild(string[] roots, bool rebuild, IProgress<string> progress, CancellationToken stop)
        {
            var cache = new SearchIndexCache(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ProjectTabs", "full-disk-index.bin"));
            var signature = VolumeSignature(roots);
            if (!rebuild && signature != null)
            {
                lock (CommitLock)
                {
                    stop.ThrowIfCancellationRequested();
                    if (memorySignature == signature && memoryIndex != null) return memoryIndex;
                }
                var saved = cache.TryLoad(signature, stop);
                if (saved != null)
                {
                    Remember(signature, saved, stop);
                    return saved;
                }
            }

            progress.Report("正在扫描本地磁盘，建立全盘索引…");
            var index = SearchIndex.Build(roots, stop, true, progress);
            if (!index.FailedDrive && signature != null && signature == VolumeSignature(roots))
            {
                progress.Report("正在保存全盘索引…");
                cache.TrySave(index, signature, stop);
                Remember(signature, index, stop);
            }
            return index;
        }

        private static void Remember(string signature, SearchIndex index, CancellationToken stop)
        {
            lock (CommitLock)
            {
                stop.ThrowIfCancellationRequested();
                memorySignature = signature;
                memoryIndex = index;
            }
        }

        internal SearchIndex TryLoad(string signature, CancellationToken stop)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                    BufferSize, FileOptions.SequentialScan))
                using (var reader = new BinaryReader(stream))
                {
                    stop.ThrowIfCancellationRequested();
                    if (reader.ReadInt32() != Format || reader.ReadString() != signature) return null;
                    var ticks = reader.ReadInt64();
                    var skipped = reader.ReadInt32();
                    var count = reader.ReadInt32();
                    if (ticks <= 0 || ticks > DateTime.MaxValue.Ticks || skipped < 0 || count < 0 ||
                        count > (stream.Length - stream.Position) / 3) return null;

                    var entries = new List<SearchEntry>(Math.Min(100000, count));
                    string previousParent = null;
                    for (int i = 0; i < count; i++)
                    {
                        stop.ThrowIfCancellationRequested();
                        var folder = reader.ReadByte();
                        var fullPath = reader.ReadString();
                        int separator = fullPath.LastIndexOf((char)92);
                        if (separator < 0) return null;
                        var name = fullPath.Substring(separator + 1);
                        if (folder > 1 || string.IsNullOrEmpty(name) || !(fullPath.StartsWith(@"\\", StringComparison.Ordinal) || (fullPath.Length >= 3 && fullPath[1] == ':' && fullPath[2] == (char)92))) return null;
                        int parentLength = separator == 2 && fullPath[1] == ':' ? 3 : separator;
                        if (previousParent == null || previousParent.Length != parentLength ||
                            string.CompareOrdinal(previousParent, 0, fullPath, 0, parentLength) != 0)
                            previousParent = fullPath.Substring(0, parentLength);
                        entries.Add(new SearchEntry(name, previousParent, folder != 0));
                    }
                    if (stream.Position != stream.Length) return null;
                    return new SearchIndex(entries, skipped) { SavedAtUtc = new DateTime(ticks, DateTimeKind.Utc), LoadedFromDisk = true };
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (SecurityException) { return null; }
            catch (ArgumentException) { return null; }
            catch (FormatException) { return null; }
        }

        internal void TrySave(SearchIndex index, string signature, CancellationToken stop)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                stop.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var savedAt = DateTime.UtcNow;
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize))
                using (var writer = new BinaryWriter(stream))
                {
                    writer.Write(Format);
                    writer.Write(signature);
                    writer.Write(savedAt.Ticks);
                    writer.Write(index.Skipped);
                    writer.Write(index.Count);
                    foreach (var entry in index.Entries)
                    {
                        stop.ThrowIfCancellationRequested();
                        writer.Write((byte)(entry.IsFolder ? 1 : 0));
                        writer.Write(entry.FullPath);
                    }
                    writer.Flush();
                    stream.Flush(true);
                }
                lock (CommitLock)
                {
                    stop.ThrowIfCancellationRequested();
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                index.SavedAtUtc = savedAt;
            }
            catch (IOException error) { index.CacheIssue = error.Message; }
            catch (UnauthorizedAccessException error) { index.CacheIssue = error.Message; }
            catch (SecurityException error) { index.CacheIssue = error.Message; }
            catch (EncoderFallbackException error) { index.CacheIssue = error.Message; }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (SecurityException) { }
            }
        }
    }
}
