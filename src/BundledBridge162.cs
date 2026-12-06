// The bundled native engine is independent of a system ProxyBridge installation.
// Never overwrite a running host, change services, or replace installed drivers here.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace EpicUA {
    public static class BundledBridge162 {
        public const string DirectoryName = "bridge162";
        const string ResourcePrefix = "VPNProxy.Bridge.";
        sealed class Entry {
            public readonly string Name, Sha256;
            public readonly bool Replaceable;
            public Entry(string name, string sha256, bool replaceable) {
                Name = name; Sha256 = sha256; Replaceable = replaceable;
            }
        }
        static readonly Entry[] Entries = {
            new Entry("ProxyBridgeCore.dll", "1996D5564A6C6F9B58A25E64781ACBC07720CBAC530E2706CE4A58F20EA18D14", false),
            new Entry("WinDivert.dll", "C1E060EE19444A259B2162F8AF0F3FE8C4428A1C6F694DCE20DE194AC8D7D9A2", true),
            new Entry("WinDivert64.sys", "8DA085332782708D8767BCACE5327A6EC7283C17CFB85E40B03CD2323A90DDC2", true),
            new Entry("ProxyBridge-LICENSE.txt", "525AD01340FD97DE6BEF499C80F730AED28042D5387B2460F6626184CCB688CB", false),
            new Entry("WinDivert-LICENSE.txt", "14A0CB5214D536E4FDAE6AA3F5696F981EEDA106CD026E9794BBA489EE79D628", false),
            new Entry("THIRD-PARTY-NOTICES.txt", "42758C67C007B3B9DF3B13F3C82EAAA04ABD20EEBCFE16D5F448DF95F76C56A6", false),
            new Entry("Xray-LICENSE.txt", "1F256ECAD192880510E84AD60474EAB7589218784B9A50BC7CEEE34C2B91F1D5", false),
            new Entry("WinDivert-2.2.2-source.zip", "25054821D47EC0EF2227C79F3D6688A3A11D6A128D8F103710D1022E92EA1054", false)
        };

        // Capability detection checks the signed application's resources, never Program Files.
        public static bool Available {
            get {
                var names = new HashSet<string>(typeof(BundledBridge162).Assembly.GetManifestResourceNames(), StringComparer.Ordinal);
                foreach (var entry in Entries) if (!names.Contains(ResourcePrefix + entry.Name)) return false;
                return true;
            }
        }

        // appDirectory is the application's own data/install directory. The return value
        // is suitable for placing the separately versioned app-owned bridge host beside it.
        public static string Ensure(string appDirectory) {
            if (String.IsNullOrWhiteSpace(appDirectory)) throw new ArgumentException("An application directory is required.", "appDirectory");
            string destination = Path.Combine(Path.GetFullPath(appDirectory), DirectoryName);
            byte[][] content = ReadVerifiedResources(); // Verify all bytes before touching disk.
            if (Directory.Exists(destination)) CheckRegularDirectory(destination);
            Directory.CreateDirectory(destination);
            CheckRegularDirectory(destination);
            for (int i = 0; i < Entries.Length; i++) {
                var entry = Entries[i];
                string path = Path.Combine(destination, entry.Name);
                if (!File.Exists(path)) WriteMissing(path, content[i]);
                CheckExisting(path, entry);
            }
            return destination;
        }

        static byte[][] ReadVerifiedResources() {
            var result = new byte[Entries.Length][];
            Assembly assembly = typeof(BundledBridge162).Assembly;
            for (int i = 0; i < Entries.Length; i++) {
                var entry = Entries[i];
                using (Stream stream = assembly.GetManifestResourceStream(ResourcePrefix + entry.Name)) {
                    if (stream == null) throw new IOException("Bundled bridge resource is missing: " + entry.Name);
                    using (var buffer = new MemoryStream()) {
                        stream.CopyTo(buffer);
                        result[i] = buffer.ToArray();
                    }
                }
                using (var sha = SHA256.Create()) {
                    if (Hex(sha.ComputeHash(result[i])) != entry.Sha256)
                        throw new IOException("Bundled bridge resource failed its SHA-256 check: " + entry.Name);
                }
            }
            return result;
        }

        static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", ""); }

        static void CheckRegularDirectory(string path) {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                throw new IOException("The bundled bridge directory must be a regular application-owned directory: " + path);
        }

        static void CheckExisting(string path, Entry entry) {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("The bundled bridge file must be a regular file: " + path);
            // LGPL replacements are deliberate user choices. Preserve them, including
            // while locked by a host; native loading checks their ABI and Windows signing.
            if (entry.Replaceable) return;
            string hash;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sha = SHA256.Create()) { hash = Hex(sha.ComputeHash(file)); }
            if (hash != entry.Sha256)
                throw new IOException("Existing bundled bridge file differs from this release and was not overwritten: " + path +
                    ". Stop VPN Proxy and its bridge host before restoring or removing that file, then start VPN Proxy again.");
        }

        static void WriteMissing(string path, byte[] content) {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    file.Write(content, 0, content.Length);
                    file.Flush(true);
                }
                // Move in the same directory is atomic and cannot overwrite a winner
                // from a concurrent extractor or a library the user already provided.
                try { File.Move(temporary, path); }
                catch (IOException) { if (!File.Exists(path)) throw; }
            } finally {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
