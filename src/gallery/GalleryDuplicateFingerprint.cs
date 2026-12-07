using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using ICSharpCode.SharpZipLib.Zip;
using Valve.Newtonsoft.Json;
using Valve.Newtonsoft.Json.Linq;

namespace VPB
{
    internal static class GalleryDuplicateFingerprint
    {
        private const int MaxArchiveEntries = 64000;
        private const int MaxAssetFiles = 256;
        private const int MaxDocumentBytes = 4 * 1024 * 1024;
        private const long MaxAssetBytes = 128L * 1024 * 1024;
        private static readonly string[] PresetRoots = {
            "custom/atom/person/skin/", "custom/atom/person/hair/", "custom/atom/person/clothing/"
        };

        internal static string GroupKey(string internalPath)
        {
            if (string.IsNullOrEmpty(internalPath)) return null;
            string path = internalPath.Replace('\\', '/').ToLowerInvariant();
            if (!IsSafeMember(path)) return null;
            string ext = Extension(path);
            if (path.StartsWith("custom/scripts/", StringComparison.Ordinal))
                return ext == ".cslist" || ext == ".cs" || ext == ".dll" ? path : null;
            if (path.StartsWith("custom/clothing/", StringComparison.Ordinal) || path.StartsWith("custom/hair/", StringComparison.Ordinal))
                return ext == ".vam" || ext == ".vap" ? path : null;
            if (ext == ".vap")
                foreach (string root in PresetRoots)
                    if (path.StartsWith(root, StringComparison.Ordinal)) return path;
            return null;
        }

        internal sealed class Archive : IDisposable
        {
            private readonly string path;
            private readonly Func<bool> cancelled;
            private readonly Dictionary<string, ZipEntry> members = new Dictionary<string, ZipEntry>(StringComparer.OrdinalIgnoreCase);
            private readonly byte[] buffer = new byte[32768];
            private ZipFile zip;
            private JObject metadata;
            private bool readMetadata;
            private string pluginPayload;
            private bool checkedPluginPayload;

            internal Archive(string archivePath, Func<bool> cancelled)
            {
                this.path = archivePath;
                this.cancelled = cancelled;
                if (string.IsNullOrEmpty(path) || IsCancelled()) return;
                try
                {
                    using (var guard = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (!AcceptDirectory(guard)) return;
                        zip = VarPackage.OpenZipFileForRead(path, VarPackage.DetectZipNameCodePage(path));
                    }
                    if (zip.Count > MaxArchiveEntries) throw new InvalidDataException();
                    foreach (ZipEntry entry in zip)
                    {
                        if (IsCancelled()) throw new InvalidDataException();
                        if (!entry.IsFile) continue;
                        string name = entry.Name.Replace('\\', '/');
                        if (!IsSafeMember(name) || members.ContainsKey(name)) throw new InvalidDataException();
                        members.Add(name, entry);
                    }
                }
                catch (Exception)
                {
                    Dispose();
                }
            }

            private static bool AcceptDirectory(FileStream stream)
            {
                const int footerSize = 22;
                long length = stream.Length;
                if (length < footerSize || length > 2L * 1024 * 1024 * 1024) return false;
                int count = (int)Math.Min(length, footerSize + ushort.MaxValue);
                stream.Position = length - count;
                byte[] tail = new byte[count];
                int offset = 0;
                while (offset < count)
                {
                    int taken = stream.Read(tail, offset, count - offset);
                    if (taken == 0) return false;
                    offset += taken;
                }
                for (int i = count - footerSize; i >= 0; i--)
                {
                    if (tail[i] != 0x50 || BitConverter.ToUInt32(tail, i) != 0x06054b50
                        || i + footerSize + BitConverter.ToUInt16(tail, i + 20) != count) continue;
                    int entries = BitConverter.ToUInt16(tail, i + 10);
                    uint directoryBytes = BitConverter.ToUInt32(tail, i + 12);
                    long start = BitConverter.ToUInt32(tail, i + 16);
                    return BitConverter.ToUInt32(tail, i + 4) == 0 && entries <= MaxArchiveEntries
                        && entries == BitConverter.ToUInt16(tail, i + 8) && directoryBytes <= 32 * 1024 * 1024
                        && start + directoryBytes == length - count + i;
                }
                return false;
            }

            internal string Fingerprint(string internalPath, out bool standalone)
            {
                standalone = false;
                string key = GroupKey(internalPath);
                if (zip == null || key == null || IsCancelled() || !members.ContainsKey(key)) return null;
                try
                {
                    var asset = new AssetReader(zip, members, buffer, cancelled, key);
                    string fingerprint;
                    if (key.StartsWith("custom/scripts/", StringComparison.Ordinal))
                    {
                        if (Extension(key) == ".cslist") asset.ValidateScriptList(key);
                        if (!checkedPluginPayload)
                        {
                            checkedPluginPayload = true;
                            JObject meta = Metadata();
                            if (meta == null) return null;
                            JToken deps = meta["dependencies"];
                            if (deps != null && deps.Type != JTokenType.Object) return null;
                            foreach (string member in members.Keys)
                                if (!string.Equals(member, "meta.json", StringComparison.OrdinalIgnoreCase))
                                    asset.HashOnly(member);
                            pluginPayload = asset.Digest(deps == null ? "{}" : deps.ToString(Formatting.None));
                        }
                        if (pluginPayload == null) return null;
                        fingerprint = key + "|" + pluginPayload;
                    }
                    else
                    {
                        asset.Visit(key);
                        fingerprint = asset.Digest("");
                    }
                    standalone = asset.IsStandalone(key, path, Metadata());
                    return fingerprint;
                }
                catch (Exception)
                {
                    return null;
                }
            }

            private JObject Metadata()
            {
                if (!readMetadata)
                {
                    readMetadata = true;
                    ZipEntry entry;
                    if (members.TryGetValue("meta.json", out entry) && !entry.IsCrypted && entry.Size > 0
                        && entry.Size <= MaxDocumentBytes && entry.CompressedSize >= 0 && entry.CompressedSize <= MaxDocumentBytes)
                    {
                        try
                        {
                            byte[] bytes = new byte[(int)entry.Size];
                            using (Stream stream = zip.GetInputStream(entry))
                            {
                                int offset = 0;
                                while (offset < bytes.Length)
                                {
                                    if (IsCancelled()) return null;
                                    int count = stream.Read(bytes, offset, Math.Min(buffer.Length, bytes.Length - offset));
                                    if (count == 0) return null;
                                    offset += count;
                                }
                                if (stream.ReadByte() >= 0) return null;
                            }
                            metadata = AssetReader.ParseDocument(bytes);
                        }
                        catch (Exception) { return null; }
                    }
                }
                return metadata;
            }

            private bool IsCancelled()
            {
                return cancelled != null && cancelled();
            }

            public void Dispose()
            {
                if (zip != null) zip.Close();
                zip = null;
                members.Clear();
            }
        }

        private static bool IsSafeMember(string path)
        {
            return path.Length > 0 && path.Length <= 1024 && !path.StartsWith("/", StringComparison.Ordinal)
                && path.IndexOf(':') < 0 && path.IndexOf('\0') < 0 && path.IndexOf("//", StringComparison.Ordinal) < 0
                && !path.StartsWith("../", StringComparison.Ordinal) && !path.StartsWith("./", StringComparison.Ordinal)
                && path.IndexOf("/../", StringComparison.Ordinal) < 0 && path.IndexOf("/./", StringComparison.Ordinal) < 0
                && !path.EndsWith("/..", StringComparison.Ordinal) && !path.EndsWith("/.", StringComparison.Ordinal);
        }

        private static string Extension(string path)
        {
            int dot = path.LastIndexOf('.');
            return dot > path.LastIndexOf('/') ? path.Substring(dot).ToLowerInvariant() : "";
        }

        private static string Folder(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? "" : path.Substring(0, slash + 1);
        }

        private sealed class AssetReader
        {
            private readonly ZipFile zip;
            private readonly Dictionary<string, ZipEntry> members;
            private readonly SortedDictionary<string, string> hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
            private readonly byte[] buffer;
            private readonly Func<bool> cancelled;
            private long remaining = MaxAssetBytes;
            private long compressedRemaining = MaxAssetBytes;
            private string declaredCreator;
            private readonly string rootKey;

            internal AssetReader(ZipFile zip, Dictionary<string, ZipEntry> members, byte[] buffer, Func<bool> cancelled, string rootKey)
            {
                this.zip = zip;
                this.members = members;
                this.buffer = buffer;
                this.cancelled = cancelled;
                this.rootKey = rootKey;
            }

            internal void HashOnly(string path)
            {
                ReadEntry(path, false);
            }

            private byte[] ReadEntry(string path, bool text)
            {
                ZipEntry entry;
                if (!members.TryGetValue(path, out entry) || hashes.Count >= MaxAssetFiles || entry.IsCrypted
                    || entry.Size < 0 || entry.Size > remaining || entry.CompressedSize < 0
                    || entry.CompressedSize > compressedRemaining) throw new InvalidDataException();
                remaining -= entry.Size;
                compressedRemaining -= entry.CompressedSize;
                if (text && entry.Size > MaxDocumentBytes) throw new InvalidDataException();
                byte[] document = text ? new byte[(int)entry.Size] : null;
                using (Stream input = zip.GetInputStream(entry))
                using (SHA256 sha = SHA256.Create())
                {
                    long read = 0;
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (cancelled != null && cancelled()) throw new InvalidDataException();
                        if (count > entry.Size - read) throw new InvalidDataException();
                        if (document != null) Buffer.BlockCopy(buffer, 0, document, (int)read, count);
                        sha.TransformBlock(buffer, 0, count, buffer, 0);
                        read += count;
                    }
                    if (read != entry.Size) throw new InvalidDataException();
                    sha.TransformFinalBlock(buffer, 0, 0);
                    hashes.Add(path.ToLowerInvariant(), Convert.ToBase64String(sha.Hash));
                }

                return document;
            }

            internal void Visit(string path)
            {
                string key = path.ToLowerInvariant();
                if (hashes.ContainsKey(key)) return;
                string ext = Extension(key);
                bool json = ext == ".vam" || ext == ".vap" || ext == ".vaj" || ext == ".json";
                if (ext == ".cs" || ext == ".cslist" || ext == ".dll") throw new InvalidDataException();
                byte[] document = ReadEntry(path, json);
                if (ext == ".vam")
                {
                    string stem = path.Substring(0, path.Length - 4);
                    Visit(stem + ".vab");
                    Visit(stem + ".vaj");
                }
                if (json)
                {
                    JObject obj = ParseDocument(document);
                    if (key == rootKey) declaredCreator = (string)obj["creatorName"];
                    foreach (JToken token in obj.Descendants())
                    {
                        if (token.Type != JTokenType.String) continue;
                        string value = (string)token;
                        if (ext == ".vap" && value.IndexOf(':') >= 0 && value.IndexOf(":/", StringComparison.Ordinal) < 0)
                            throw new InvalidDataException();
                        var property = token.Parent as JProperty;
                        bool fileField = property != null && (property.Name.StartsWith("customTexture_", StringComparison.OrdinalIgnoreCase)
                            || property.Name.EndsWith("Url", StringComparison.OrdinalIgnoreCase)
                            || property.Name.EndsWith("Path", StringComparison.OrdinalIgnoreCase));
                        VisitReference(path, value, fileField);
                    }
                }
            }

            internal static JObject ParseDocument(byte[] bytes)
            {
                using (var stream = new MemoryStream(bytes, false))
                using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
                using (var json = new JsonTextReader(reader))
                {
                    json.MaxDepth = 48;
                    json.DateParseHandling = DateParseHandling.None;
                    JObject obj = JObject.Load(json);
                    if (json.Read()) throw new InvalidDataException();
                    return obj;
                }
            }

            private void VisitReference(string document, string value, bool fileField)
            {
                if (string.IsNullOrEmpty(value)) return;
                string name = value.Replace('\\', '/');
                bool qualified = name.IndexOf(":/", StringComparison.Ordinal) >= 0;
                bool looksLikePath = name.IndexOf('/') >= 0 || IsAssetExtension(Extension(name));
                if (!looksLikePath && !fileField) return;
                if (qualified)
                {
                    if (!name.StartsWith("SELF:/", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                    VisitLocal(name.Substring(6));
                }
                else if (name.StartsWith("Custom/", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Saves/", StringComparison.OrdinalIgnoreCase))
                    VisitLocal(name);
                else
                    VisitLocal(Folder(document) + (name.StartsWith("./", StringComparison.Ordinal) ? name.Substring(2) : name));
            }

            private static bool IsAssetExtension(string ext)
            {
                switch (ext)
                {
                    case ".jpg": case ".jpeg": case ".png": case ".tif": case ".tiff": case ".bmp": case ".tga":
                    case ".dds": case ".exr": case ".assetbundle": case ".vap": case ".vam": case ".vaj":
                    case ".vab": case ".vmb": case ".vmi": case ".json": case ".cs": case ".cslist": case ".dll":
                        return true;
                    default:
                        return false;
                }
            }

            private void VisitLocal(string name)
            {
                if (!IsSafeMember(name)) throw new InvalidDataException();
                Visit(name);
            }

            internal void ValidateScriptList(string path)
            {
                string code = new UTF8Encoding(false, true).GetString(ReadEntry(path, true)).TrimStart('\uFEFF');
                hashes.Clear();
                remaining = MaxAssetBytes;
                compressedRemaining = MaxAssetBytes;
                using (var reader = new StringReader(code))
                {
                    bool found = false;
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        line = line.Trim().Replace('\\', '/');
                        if (line.Length == 0) continue;
                        string resolved = line.StartsWith("SELF:/", StringComparison.OrdinalIgnoreCase)
                            ? line.Substring(6) : Folder(path) + line;
                        if (!IsSafeMember(resolved) || !line.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                            || !members.ContainsKey(resolved)) throw new InvalidDataException();
                        found = true;
                    }
                    if (!found) throw new InvalidDataException();
                }
            }

            internal string Digest(string dependencies)
            {
                var text = new StringBuilder();
                text.Append(dependencies.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(dependencies);
                foreach (KeyValuePair<string, string> pair in hashes)
                    text.Append(pair.Key.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(pair.Key).Append(pair.Value);
                using (SHA256 sha = SHA256.Create())
                    return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())));
            }

            internal bool IsStandalone(string key, string archivePath, JObject root)
            {
                if (root == null) return false;
                string creator = (string)root["creatorName"];
                string package = (string)root["packageName"];
                if (string.IsNullOrEmpty(creator) || string.IsNullOrEmpty(package)) return false;
                string uid = Path.GetFileNameWithoutExtension(archivePath);
                int dot = uid.LastIndexOf('.');
                int version;
                if (dot < 0 || !int.TryParse(uid.Substring(dot + 1), out version)
                    || !string.Equals(uid.Substring(0, dot), creator + "." + package, StringComparison.OrdinalIgnoreCase)) return false;
                string[] parts = key.Split('/');
                bool authored = !string.IsNullOrEmpty(declaredCreator) ? SameLabel(creator, declaredCreator)
                    : Array.Exists(parts, part => SameLabel(part, creator));
                string basename = Path.GetFileNameWithoutExtension(key);
                if (basename.StartsWith("preset_", StringComparison.Ordinal)) basename = basename.Substring(7);
                return authored && (SameLabel(basename, package) || SameLabel(parts[parts.Length - 2], package));
            }

            private static bool SameLabel(string a, string b)
            {
                string first = CompactLabel(a);
                return first.Length > 0 && first == CompactLabel(b);
            }

            private static string CompactLabel(string value)
            {
                var result = new StringBuilder();
                foreach (char c in value)
                    if (char.IsLetterOrDigit(c)) result.Append(char.ToLowerInvariant(c));
                return result.ToString();
            }
        }
    }
}
