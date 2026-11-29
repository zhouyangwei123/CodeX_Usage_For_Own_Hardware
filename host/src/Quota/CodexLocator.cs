using System;
using System.Collections.Generic;
using System.IO;

namespace CodexToolsHost.Quota
{
    public static class CodexLocator
    {
        internal static string BundledBinDirectory
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(local, "OpenAI", "Codex", "bin");
            }
        }

        public static string Find()
        {
            string binRoot = BundledBinDirectory;
            var candidates = new List<FileInfo>();
            if (Directory.Exists(binRoot))
            {
                foreach (string directory in Directory.GetDirectories(binRoot))
                {
                    string path = Path.Combine(directory, "codex.exe");
                    if (File.Exists(path)) candidates.Add(new FileInfo(path));
                }
            }
            candidates.Sort(delegate(FileInfo left, FileInfo right)
            {
                return right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc);
            });
            if (candidates.Count > 0) return candidates[0].FullName;

            string pathValue = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (string directory in pathValue.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(directory)) continue;
                try
                {
                    string candidate = Path.Combine(directory.Trim(), "codex.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
            return null;
        }
    }
}
