using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Linq;

namespace PlainFrameSetup
{
    // The allowed relative paths and hashes live inside the installer and uninstaller stubs.
    // Never treat an arbitrary user-selected folder, its children, or an editable text file as product-owned.
    internal static class SetupFiles
    {
        private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
        private static readonly Dictionary<string, string> Inventory = ReadInventory();

        private static Dictionary<string, string> ReadInventory()
        {
            var files = new Dictionary<string, string>(Paths);
            using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("PlainFrame.files"))
            {
                if (input == null) throw new InvalidDataException("Missing file inventory.");
                using (var reader = new StreamReader(input))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length < 66 || line[64] != ' ') throw new InvalidDataException("Invalid file inventory.");
                        string rel = line.Substring(65);
                        if (!rel.StartsWith(@"app\", StringComparison.OrdinalIgnoreCase) && !Paths.Equals(rel, "PlainFrame.exe"))
                            throw new InvalidDataException(rel);
                        if (rel.Contains("..") || rel.Contains(":") || rel.Contains("/")) throw new InvalidDataException(rel);
                        files.Add(rel, line.Substring(0, 64));
                    }
                }
            }
            if (!files.ContainsKey(@"app\PlainFrame.exe") || !files.ContainsKey("PlainFrame.exe"))
                throw new InvalidDataException("Incomplete package.");
            return files;
        }

        public static string Normalize(string input)
        {
            bool zh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            if (String.IsNullOrWhiteSpace(input)) throw new ArgumentException(zh ? "请选择安装目录。" : "Choose an installation folder.");
            string raw = input.Trim().Trim('"');
            if (!Path.IsPathRooted(raw) || raw.Length < 3 ||
                (raw[1] != ':' && !raw.StartsWith(@"\\", StringComparison.Ordinal)) ||
                (raw[1] == ':' && raw[2] != '\\' && raw[2] != '/'))
                throw new ArgumentException(zh ? "请填写完整的安装路径，或点击「更改」选择目录。" : "Use a full path or choose a folder with Change.");
            var root = new DirectoryInfo(Path.GetFullPath(raw));
            if (root.Parent == null) throw new ArgumentException(zh ? "请在磁盘下选择一个文件夹。" : "Choose a folder inside the drive.");
            if (root.FullName.Length > 170) throw new PathTooLongException(zh ? "路径过长，请选择更短的安装路径。" : "Choose a shorter installation path.");
            if (root.Exists && (root.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(zh ? "请选择实际文件夹，无法安装到链接目录。" : "Choose a local folder outside linked directories.");
            return root.FullName.TrimEnd('\\', '/');
        }

        private static string Destination(string root, string relative)
        {
            string file = Path.GetFullPath(Path.Combine(root, relative));
            if (!file.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(relative);
            // Also check intermediate links, so a junction under app\ cannot redirect writes or removals.
            for (string current = file; !Paths.Equals(current, root); current = Path.GetDirectoryName(current))
            {
                if (String.IsNullOrEmpty(current)) throw new InvalidDataException(relative);
                if ((Directory.Exists(current) || File.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException((CultureInfo.CurrentUICulture.Name.StartsWith("zh") ? "无法处理链接目录 " : "Linked destination ") + current);
            }
            return file;
        }

        private static string Hash(string file)
        {
            using (var sha = SHA256.Create())
            using (var input = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
        }

        public static long PayloadSize()
        {
            string self = SetupEngine.GetSelfExePath();
            long offset, length;
            if (!SetupEngine.TryFindPayload(self, out offset, out length)) return 0;
            using (var stream = File.OpenRead(self))
            using (var payload = new SubStream(stream, offset, length))
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
            {
                long size = offset;
                foreach (var item in zip.Entries) size += item.Length;
                return size;
            }
        }

        public static long Deploy(string target, bool portable, Action<double, string> progress, bool zh)
        {
            string self = SetupEngine.GetSelfExePath();
            long offset, length;
            if (!SetupEngine.TryFindPayload(self, out offset, out length))
                throw new InvalidDataException(zh ? "安装包数据不完整，请重新下载安装包。" : "Incomplete package. Download the installer again.");
            string root = Normalize(target);
            bool update = SetupEngine.IsAlreadyInstalled(root);
            if (update && !File.Exists(Path.Combine(root, "app", "PlainFrame.dll")))
                throw new IOException(zh ? "选择的目录含有同名程序，请更换目录。" : "Another application uses this name. Choose another folder.");

            Directory.CreateDirectory(root);
            string work = Path.Combine(root, ".pf-stage-" + Guid.NewGuid().ToString("N"));
            var staged = new List<string>();
            var placed = new List<string>();
            var backup = new List<string>();
            long total = 0;
            bool completed = false;
            try
            {
                Directory.CreateDirectory(work);
                progress(.03, zh ? "正在检查安装文件…" : "Checking package…");
                var missing = new HashSet<string>(Inventory.Keys, Paths);
                using (var stream = File.OpenRead(self))
                using (var payload = new SubStream(stream, offset, length))
                using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
                {
                    foreach (var entry in zip.Entries) total += entry.Length;
                    long extracted = 0;
                    byte[] buf = new byte[131072];
                    foreach (var entry in zip.Entries)
                    {
                        if (String.IsNullOrEmpty(entry.Name)) continue;
                        string rel = entry.FullName.Replace('/', '\\');
                        if (!rel.StartsWith(@"PlainFrame\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(rel);
                        rel = rel.Substring(@"PlainFrame\".Length);
                        if (!missing.Remove(rel)) throw new InvalidDataException(rel);
                        string temp = Destination(work, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(temp));
                        staged.Add(rel);
                        using (var input = entry.Open())
                        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            int read;
                            while ((read = input.Read(buf, 0, buf.Length)) != 0)
                            {
                                output.Write(buf, 0, read);
                                extracted += read;
                                progress(.05 + .66 * extracted / Math.Max(1, total), zh ? "正在解压并校验…" : "Extracting and verifying…");
                            }
                        }
                        if (!Paths.Equals(Hash(temp), Inventory[rel]))
                            throw new InvalidDataException(zh ? "文件校验失败，请重新下载安装包。" : "Package verification failed. Download it again.");
                    }
                }
                if (missing.Count > 0) throw new InvalidDataException(zh ? "安装包缺少文件。" : "Missing application files.");

                if (!portable)
                {
                    staged.Add("Uninstall.exe");
                    using (var input = File.OpenRead(self))
                    using (var output = new FileStream(Path.Combine(work, "Uninstall.exe"), FileMode.CreateNew, FileAccess.Write))
                    {
                        byte[] bytes = new byte[65536];
                        for (long remaining = offset; remaining > 0; )
                        {
                            int n = input.Read(bytes, 0, (int)Math.Min(remaining, bytes.Length));
                            if (n < 1) throw new EndOfStreamException();
                            output.Write(bytes, 0, n);
                            remaining -= n;
                        }
                    }
                }

                foreach (string rel in staged)
                {
                    string destination = Destination(root, rel);
                    if (Directory.Exists(destination) || (!update && File.Exists(destination)))
                        throw new IOException((zh ? "存在同名文件，请更换安装位置。" : "Name conflict. Choose another folder. ") + rel);
                }
                progress(.74, zh ? "正在安装程序文件…" : "Installing application files…");
                if (update) SetupEngine.StopRunningInstances(root);
                foreach (string rel in staged)
                {
                    string final = Destination(root, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(final));
                    if (File.Exists(final))
                    {
                        string previous = Path.Combine(work, "previous", rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(previous));
                        File.Move(final, previous);
                        backup.Add(rel);
                    }
                    File.Move(Path.Combine(work, rel), final);
                    placed.Add(rel);
                    progress(.74 + .16 * placed.Count / staged.Count, zh ? "正在安装程序文件…" : "Installing application files…");
                }
                completed = true;
                return total;
            }
            finally
            {
                if (!completed)
                {
                    // A locked file during an upgrade must not leave a half-old, half-new installation.
                    placed.Reverse();
                    foreach (string rel in placed) File.Delete(Destination(root, rel));
                    foreach (string rel in backup) File.Move(Path.Combine(work, "previous", rel), Destination(root, rel));
                }
                foreach (string rel in staged)
                {
                    CleanStageFile(work, rel);
                    CleanStageFile(work, Path.Combine("previous", rel));
                }
                RemoveIfEmpty(work);
            }
        }

        private static void CleanStageFile(string root, string relative)
        {
            try
            {
                string temp = Destination(root, relative);
                File.Delete(temp);
                RemoveEmptyParents(root, temp);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void RemoveEmptyParents(string root, string file)
        {
            for (var dir = Directory.GetParent(file); dir != null && !Paths.Equals(dir.FullName, root); dir = dir.Parent)
            {
                if (!dir.Exists) continue;
                if (!RemoveIfEmpty(dir.FullName)) break;
            }
        }

        public static bool RemoveIfEmpty(string path)
        {
            try
            {
                if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                    Directory.Delete(path, false);
                return !Directory.Exists(path);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static void Remove(string target, Action<double, string> progress, bool zh)
        {
            string root = Normalize(target);
            if (!Paths.Equals(SetupEngine.GetSelfExePath(), Path.Combine(root, "Uninstall.exe")))
                throw new InvalidOperationException(zh ? "请从安装位置运行卸载程序。" : "Run Uninstall.exe from the installation folder.");
            // Verify all targets before touching the first file. Keep modified files, screenshots and unknown content.
            var owned = new List<string>();
            int scanned = 0;
            foreach (var item in Inventory)
            {
                string path = Destination(root, item.Key);
                if (File.Exists(path) && Paths.Equals(Hash(path), item.Value)) owned.Add(path);
                progress(.05 + .38 * ++scanned / Inventory.Count, zh ? "正在确认程序文件…" : "Checking installed files…");
            }
            SetupEngine.StopRunningInstances(root);
            int removed = 0;
            foreach (string file in owned)
            {
                File.Delete(file);
                RemoveEmptyParents(root, file);
                progress(.44 + .46 * ++removed / owned.Count, zh ? "正在移除程序文件…" : "Removing application files…");
            }
        }

        // Windows locks the running image until process exit. Pass only this exact image, its
        // fingerprint and PID as data. No path or user input is ever interpolated into shell code.
        public static void CleanOwnImageOnExit(bool removeEmptyRoot)
        {
            string self = SetupEngine.GetSelfExePath();
            if (removeEmptyRoot && !Paths.Equals(Path.GetFileName(self), "Uninstall.exe")) return;
            string powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var start = new ProcessStartInfo(powershell, "-NoLogo -NoProfile -NonInteractive -Command -")
            {
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            start.EnvironmentVariables["PF_IMAGE_PATH"] = self;
            start.EnvironmentVariables["PF_IMAGE_PID"] = Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);
            start.EnvironmentVariables["PF_IMAGE_HASH"] = Hash(self);
            start.EnvironmentVariables["PF_EMPTY_ROOT"] = removeEmptyRoot ? "1" : "0";
            using (var script = Assembly.GetExecutingAssembly().GetManifestResourceStream("CleanAfterExit.ps1"))
            using (var reader = new StreamReader(script))
            using (var child = Process.Start(start))
            using (var input = child.StandardInput)
            {
                input.WriteLine(reader.ReadToEnd());
                input.WriteLine();
            }
        }
    }
}
