using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ComfyUIPieBrowser
{
    public class EdgeImportResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public string SourceProfile { get; set; }
        public string SourceOrigin { get; set; }
        public int LocalStorageCount { get; set; }
        public bool CopiedIndexedDb { get; set; }
        public Dictionary<string, string> Keys { get; set; }

        public EdgeImportResult()
        {
            Keys = new Dictionary<string, string>();
        }
    }

    internal static class EdgeImporter
    {
        private static readonly string[] IgnoredExtensionKeys = new string[]
        {
            "debug",
            "shopifySelectors",
            "-walletlink:https://www.walletlink.org:EIP6963ProviderUUID"
        };

        private static readonly string[] ComfyKeyHints = new string[]
        {
            "Comfy.",
            "litegraph",
            "rgthree",
            "pysssss",
            "ComfyUI",
            "workflow",
            "crystools",
            "KJNodes",
            "cg."
        };

        public static EdgeImportResult ImportFromEdge(string targetUrl, string pieProfileDir, string importJsonPath)
        {
            var result = new EdgeImportResult();
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] edgeRoots = new string[]
            {
                Path.Combine(localAppData, "Microsoft", "Edge", "User Data"),
                Path.Combine(localAppData, "Microsoft", "Edge Beta", "User Data"),
                Path.Combine(localAppData, "Microsoft", "Edge Dev", "User Data"),
                Path.Combine(localAppData, "Microsoft", "Edge SxS", "User Data")
            };

            string targetOrigin = NormalizeOrigin(targetUrl);
            var candidateMatches = new List<OriginCandidate>();

            foreach (string root in edgeRoots)
            {
                if (!Directory.Exists(root)) continue;

                string[] profileDirs;
                try { profileDirs = Directory.GetDirectories(root); }
                catch { continue; }

                foreach (string profileDir in profileDirs)
                {
                    string lsDir = Path.Combine(profileDir, "Local Storage", "leveldb");
                    if (!Directory.Exists(lsDir)) continue;

                    string profileName = Path.GetFileName(profileDir);
                    Dictionary<string, Dictionary<string, string>> origins = ReadOriginsFromLevelDb(lsDir);

                    foreach (var kv in origins)
                    {
                        string origin = kv.Key;
                        Dictionary<string, string> filtered = FilterExtensionNoise(kv.Value);
                        if (filtered.Count == 0) continue;

                        int score = ScoreComfyOrigin(origin, targetOrigin, filtered);
                        if (score > 0)
                        {
                            candidateMatches.Add(new OriginCandidate
                            {
                                ProfileDir = profileDir,
                                ProfileName = profileName,
                                Origin = origin,
                                Keys = filtered,
                                Score = score
                            });
                        }
                    }
                }
            }

            if (candidateMatches.Count == 0)
            {
                result.Success = false;
                result.Message =
                    "No ComfyUI browser settings were found in Microsoft Edge on this PC.\r\n\r\n" +
                    "Tips:\r\n" +
                    "- Run Import-Edge-Settings.bat on the PC where you normally open ComfyUI in Edge.\r\n" +
                    "- Close Edge first if you just changed settings so Edge flushes them to disk.\r\n" +
                    "- Manual fallback (works from any browser): open ComfyUI in your browser, press F12 -> Console, run:\r\n" +
                    "  copy(JSON.stringify(localStorage))\r\n" +
                    "  and paste it into import_settings.json next to ComfyUIPieBrowser.exe.";
                return result;
            }

            // Pick the strongest ComfyUI origin match (exact origin + most ComfyUI keys)
            OriginCandidate best = candidateMatches
                .OrderByDescending(c => c.Score)
                .ThenByDescending(c => c.Keys.Count)
                .First();

            // Write clean JSON file for Pie Browser to apply on next load
            WriteJsonMap(importJsonPath, best.Keys);

            // Also copy matching IndexedDB database if Edge has one for this origin
            bool copiedIdb = CopyMatchingIndexedDb(best.ProfileDir, best.Origin, targetOrigin, pieProfileDir);

            result.Success = true;
            result.SourceProfile = best.ProfileName;
            result.SourceOrigin = best.Origin;
            result.LocalStorageCount = best.Keys.Count;
            result.CopiedIndexedDb = copiedIdb;
            result.Keys = best.Keys;
            result.Message =
                "Extracted " + best.Keys.Count + " ComfyUI settings from Edge!\r\n\r\n" +
                "Edge Profile: " + best.ProfileName + "\r\n" +
                "Edge URL: " + best.Origin + "\r\n" +
                "IndexedDB copied: " + (copiedIdb ? "Yes" : "None needed") + "\r\n\r\n" +
                "They will be applied automatically the next time ComfyUI Pie Browser loads ComfyUI.";

            return result;
        }

        private class OriginCandidate
        {
            public string ProfileDir;
            public string ProfileName;
            public string Origin;
            public Dictionary<string, string> Keys;
            public int Score;
        }

        private static string NormalizeOrigin(string url)
        {
            try
            {
                Uri u;
                if (Uri.TryCreate(url, UriKind.Absolute, out u))
                {
                    return u.IsDefaultPort
                        ? (u.Scheme + "://" + u.Host).ToLowerInvariant()
                        : (u.Scheme + "://" + u.Host + ":" + u.Port).ToLowerInvariant();
                }
            }
            catch { }
            return (url ?? "").TrimEnd('/').ToLowerInvariant();
        }

        private static Dictionary<string, string> FilterExtensionNoise(Dictionary<string, string> raw)
        {
            var clean = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in raw)
            {
                bool ignored = false;
                for (int i = 0; i < IgnoredExtensionKeys.Length; i++)
                {
                    if (string.Equals(kv.Key, IgnoredExtensionKeys[i], StringComparison.OrdinalIgnoreCase))
                    {
                        ignored = true;
                        break;
                    }
                }
                if (!ignored)
                {
                    clean[kv.Key] = kv.Value;
                }
            }
            return clean;
        }

        private static int ScoreComfyOrigin(string origin, string targetOrigin, Dictionary<string, string> keys)
        {
            string lowerOrigin = origin.ToLowerInvariant();
            int comfyKeyHits = 0;
            foreach (string k in keys.Keys)
            {
                for (int i = 0; i < ComfyKeyHints.Length; i++)
                {
                    if (k.IndexOf(ComfyKeyHints[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        comfyKeyHits++;
                        break;
                    }
                }
            }

            int score = 0;
            if (lowerOrigin == targetOrigin) score += 100;
            if (lowerOrigin == "http://127.0.0.1:8188" || lowerOrigin == "http://localhost:8188") score += 80;
            if (lowerOrigin.EndsWith(":8188")) score += 60;
            if (comfyKeyHits > 0) score += 50 + Math.Min(comfyKeyHits * 5, 100);

            return score;
        }

        private static string OriginToIndexedDbPrefix(string origin)
        {
            try
            {
                Uri u;
                if (Uri.TryCreate(origin, UriKind.Absolute, out u))
                {
                    int port = u.IsDefaultPort ? 0 : u.Port;
                    return u.Scheme.ToLowerInvariant() + "_" + u.Host.ToLowerInvariant() + "_" + port;
                }
            }
            catch { }
            return null;
        }

        private static bool CopyMatchingIndexedDb(string edgeProfileDir, string sourceOrigin, string targetOrigin, string pieProfileDir)
        {
            try
            {
                string srcPrefix = OriginToIndexedDbPrefix(sourceOrigin);
                string dstPrefix = OriginToIndexedDbPrefix(targetOrigin);
                if (string.IsNullOrEmpty(srcPrefix) || string.IsNullOrEmpty(dstPrefix)) return false;

                string srcIdbRoot = Path.Combine(edgeProfileDir, "IndexedDB");
                if (!Directory.Exists(srcIdbRoot)) return false;

                string dstIdbRoot = Path.Combine(pieProfileDir, "EBWebView", "Default", "IndexedDB");
                bool copiedAny = false;

                string[] suffixes = new string[] { ".indexeddb.leveldb", ".indexeddb.blob" };
                foreach (string suffix in suffixes)
                {
                    string srcDir = Path.Combine(srcIdbRoot, srcPrefix + suffix);
                    if (!Directory.Exists(srcDir)) continue;

                    Directory.CreateDirectory(dstIdbRoot);
                    string dstDir = Path.Combine(dstIdbRoot, dstPrefix + suffix);
                    ClearDirectorySafe(dstDir);
                    CopyDirectoryShared(srcDir, dstDir);
                    copiedAny = true;
                }

                return copiedAny;
            }
            catch
            {
                return false;
            }
        }

        private static void ClearDirectorySafe(string dir)
        {
            if (!Directory.Exists(dir)) return;
            try
            {
                foreach (string file in Directory.GetFiles(dir))
                {
                    try { File.Delete(file); } catch { }
                }
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    try { Directory.Delete(sub, true); } catch { }
                }
            }
            catch { }
        }

        private static void CopyDirectoryShared(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (string file in Directory.GetFiles(srcDir))
            {
                string name = Path.GetFileName(file);
                if (string.Equals(name, "LOCK", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    byte[] data = ReadFileShared(file);
                    File.WriteAllBytes(Path.Combine(dstDir, name), data);
                }
                catch { }
            }
            foreach (string sub in Directory.GetDirectories(srcDir))
            {
                CopyDirectoryShared(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
            }
        }

        public static void WriteJsonMap(string path, Dictionary<string, string> map)
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            int idx = 0;
            var orderedKeys = map.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            foreach (string key in orderedKeys)
            {
                sb.Append("  \"");
                sb.Append(EscapeJsonString(key));
                sb.Append("\": \"");
                sb.Append(EscapeJsonString(map[key]));
                sb.Append("\"");
                if (idx < orderedKeys.Count - 1) sb.Append(",");
                sb.AppendLine();
                idx++;
            }
            sb.AppendLine("}");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        public static string EscapeJsonString(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length + 16);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\u2028': sb.Append("\\u2028"); break;
                    case '\u2029': sb.Append("\\u2029"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.AppendFormat("\\u{0:x4}", (int)c);
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }

        // =========================================================================
        // Minimal self-contained LevelDB (.ldb + .log) & Snappy reader
        // =========================================================================

        private struct LevelDbRecord
        {
            public byte[] UserKey;
            public byte[] Value;
            public bool Deleted;
            public ulong Seq;
        }

        public static Dictionary<string, Dictionary<string, string>> ReadOriginsFromLevelDb(string dir)
        {
            var latest = new Dictionary<string, LevelDbRecord>(StringComparer.Ordinal);
            string[] files;
            try
            {
                files = Directory.GetFiles(dir)
                    .Where(f => f.EndsWith(".ldb", StringComparison.OrdinalIgnoreCase) ||
                                f.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch
            {
                return new Dictionary<string, Dictionary<string, string>>();
            }

            foreach (string file in files)
            {
                byte[] buf;
                try { buf = ReadFileShared(file); }
                catch { continue; }

                List<LevelDbRecord> records;
                try
                {
                    records = file.EndsWith(".ldb", StringComparison.OrdinalIgnoreCase)
                        ? ReadLdb(buf)
                        : ReadLog(buf);
                }
                catch
                {
                    continue;
                }

                for (int i = 0; i < records.Count; i++)
                {
                    LevelDbRecord r = records[i];
                    string keyHex = BitConverter.ToString(r.UserKey);
                    LevelDbRecord prev;
                    if (!latest.TryGetValue(keyHex, out prev) || r.Seq >= prev.Seq)
                    {
                        latest[keyHex] = r;
                    }
                }
            }

            var origins = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (LevelDbRecord r in latest.Values)
            {
                if (r.Deleted || r.UserKey == null || r.UserKey.Length < 4) continue;
                if (r.UserKey[0] != 0x5F) continue; // '_' prefix for localStorage keys

                int nulIdx = Array.IndexOf(r.UserKey, (byte)0x00, 1);
                if (nulIdx <= 1 || nulIdx >= r.UserKey.Length - 1) continue;

                string origin = Encoding.UTF8.GetString(r.UserKey, 1, nulIdx - 1);
                string storageKey = DecodeChromiumString(r.UserKey, nulIdx + 1, r.UserKey.Length - nulIdx - 1);
                string storageVal = DecodeChromiumString(r.Value, 0, r.Value.Length);

                Dictionary<string, string> map;
                if (!origins.TryGetValue(origin, out map))
                {
                    map = new Dictionary<string, string>(StringComparer.Ordinal);
                    origins[origin] = map;
                }
                map[storageKey] = storageVal;
            }

            return origins;
        }

        private static byte[] ReadFileShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var ms = new MemoryStream())
            {
                fs.CopyTo(ms);
                return ms.ToArray();
            }
        }

        private static string DecodeChromiumString(byte[] buf, int offset, int count)
        {
            if (buf == null || count <= 0) return "";
            byte prefix = buf[offset];
            if (prefix == 0x00)
            {
                return Encoding.Unicode.GetString(buf, offset + 1, count - 1);
            }
            if (prefix == 0x01)
            {
                return Encoding.GetEncoding(28591).GetString(buf, offset + 1, count - 1);
            }
            return Encoding.UTF8.GetString(buf, offset, count);
        }

        private static ulong ReadVarint(byte[] buf, ref int pos)
        {
            ulong val = 0;
            int shift = 0;
            while (pos < buf.Length && shift < 64)
            {
                byte b = buf[pos++];
                val |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
            return val;
        }

        private static byte[] SnappyUncompress(byte[] src, int srcOffset, int srcLen)
        {
            int pos = srcOffset;
            int end = srcOffset + srcLen;
            int uncompressedLen = 0;
            int shift = 0;
            while (pos < end)
            {
                byte b = src[pos++];
                uncompressedLen |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
            if (uncompressedLen < 0 || uncompressedLen > 64 * 1024 * 1024)
                return new byte[0];

            byte[] dst = new byte[uncompressedLen];
            int dpos = 0;

            while (pos < end)
            {
                byte tag = src[pos++];
                int type = tag & 0x03;
                if (type == 0)
                {
                    int litLen = (tag >> 2) + 1;
                    if (litLen > 60)
                    {
                        int extra = litLen - 60;
                        litLen = 0;
                        for (int i = 0; i < extra && pos < end; i++)
                        {
                            litLen |= src[pos++] << (8 * i);
                        }
                        litLen += 1;
                    }
                    if (pos + litLen > end || dpos + litLen > dst.Length) break;
                    Buffer.BlockCopy(src, pos, dst, dpos, litLen);
                    pos += litLen;
                    dpos += litLen;
                }
                else
                {
                    int copyLen;
                    int offset;
                    if (type == 1)
                    {
                        copyLen = ((tag >> 2) & 0x07) + 4;
                        if (pos >= end) break;
                        offset = ((tag & 0xE0) << 3) | src[pos++];
                    }
                    else if (type == 2)
                    {
                        copyLen = (tag >> 2) + 1;
                        if (pos + 2 > end) break;
                        offset = src[pos] | (src[pos + 1] << 8);
                        pos += 2;
                    }
                    else
                    {
                        copyLen = (tag >> 2) + 1;
                        if (pos + 4 > end) break;
                        offset = src[pos] | (src[pos + 1] << 8) | (src[pos + 2] << 16) | (src[pos + 3] << 24);
                        pos += 4;
                    }

                    if (offset <= 0 || offset > dpos || dpos + copyLen > dst.Length) break;
                    for (int i = 0; i < copyLen; i++)
                    {
                        dst[dpos] = dst[dpos - offset];
                        dpos++;
                    }
                }
            }

            if (dpos == dst.Length) return dst;
            byte[] trimmed = new byte[dpos];
            Buffer.BlockCopy(dst, 0, trimmed, 0, dpos);
            return trimmed;
        }

        private static byte[] ReadBlock(byte[] buf, int off, int size)
        {
            if (off < 0 || size < 0 || off + size >= buf.Length) return new byte[0];
            byte compType = buf[off + size];
            if (compType == 1)
            {
                return SnappyUncompress(buf, off, size);
            }
            if (compType == 0)
            {
                byte[] raw = new byte[size];
                Buffer.BlockCopy(buf, off, raw, 0, size);
                return raw;
            }
            return new byte[0];
        }

        private static List<KeyValuePair<byte[], byte[]>> ParseBlockEntries(byte[] block)
        {
            var entries = new List<KeyValuePair<byte[], byte[]>>();
            if (block == null || block.Length < 4) return entries;
            int numRestarts = BitConverter.ToInt32(block, block.Length - 4);
            if (numRestarts < 0) return entries;
            int limit = block.Length - 4 - numRestarts * 4;
            if (limit <= 0 || limit > block.Length) return entries;

            int pos = 0;
            byte[] prevKey = new byte[0];
            while (pos < limit)
            {
                int shared = (int)ReadVarint(block, ref pos);
                int nonShared = (int)ReadVarint(block, ref pos);
                int valLen = (int)ReadVarint(block, ref pos);
                if (shared < 0 || nonShared < 0 || valLen < 0 || shared > prevKey.Length || pos + nonShared + valLen > limit)
                    break;

                byte[] key = new byte[shared + nonShared];
                if (shared > 0) Buffer.BlockCopy(prevKey, 0, key, 0, shared);
                if (nonShared > 0) Buffer.BlockCopy(block, pos, key, shared, nonShared);
                pos += nonShared;

                byte[] val = new byte[valLen];
                if (valLen > 0) Buffer.BlockCopy(block, pos, val, 0, valLen);
                pos += valLen;

                prevKey = key;
                entries.Add(new KeyValuePair<byte[], byte[]>(key, val));
            }
            return entries;
        }

        private static List<LevelDbRecord> ReadLdb(byte[] buf)
        {
            var all = new List<LevelDbRecord>();
            if (buf.Length < 48) return all;

            int pos = buf.Length - 48;
            ReadVarint(buf, ref pos); // metaindex offset
            ReadVarint(buf, ref pos); // metaindex size
            int idxOff = (int)ReadVarint(buf, ref pos);
            int idxSize = (int)ReadVarint(buf, ref pos);

            byte[] indexBlock = ReadBlock(buf, idxOff, idxSize);
            var indexEntries = ParseBlockEntries(indexBlock);

            foreach (var ie in indexEntries)
            {
                int p = 0;
                int bOff = (int)ReadVarint(ie.Value, ref p);
                int bSize = (int)ReadVarint(ie.Value, ref p);
                byte[] dataBlock = ReadBlock(buf, bOff, bSize);
                var dataEntries = ParseBlockEntries(dataBlock);

                foreach (var e in dataEntries)
                {
                    if (e.Key.Length < 8) continue;
                    int userKeyLen = e.Key.Length - 8;
                    byte[] userKey = new byte[userKeyLen];
                    Buffer.BlockCopy(e.Key, 0, userKey, 0, userKeyLen);
                    ulong trailer = BitConverter.ToUInt64(e.Key, userKeyLen);
                    byte valType = (byte)(trailer & 0xFF);
                    ulong seq = trailer >> 8;

                    all.Add(new LevelDbRecord
                    {
                        UserKey = userKey,
                        Value = e.Value,
                        Deleted = (valType == 0),
                        Seq = seq
                    });
                }
            }

            return all;
        }

        private static List<LevelDbRecord> ReadLog(byte[] buf)
        {
            var batches = new List<byte[]>();
            int blockOff = 0;
            var partial = new MemoryStream();
            bool inPartial = false;

            while (blockOff < buf.Length)
            {
                int blockEnd = Math.Min(blockOff + 32768, buf.Length);
                int pos = blockOff;
                while (pos + 7 <= blockEnd)
                {
                    int len = buf[pos + 4] | (buf[pos + 5] << 8);
                    byte type = buf[pos + 6];
                    pos += 7;
                    if (type == 0 || pos + len > blockEnd) break;

                    if (type == 1)
                    {
                        byte[] chunk = new byte[len];
                        Buffer.BlockCopy(buf, pos, chunk, 0, len);
                        batches.Add(chunk);
                    }
                    else if (type == 2)
                    {
                        partial.SetLength(0);
                        partial.Write(buf, pos, len);
                        inPartial = true;
                    }
                    else if (type == 3 && inPartial)
                    {
                        partial.Write(buf, pos, len);
                    }
                    else if (type == 4 && inPartial)
                    {
                        partial.Write(buf, pos, len);
                        batches.Add(partial.ToArray());
                        partial.SetLength(0);
                        inPartial = false;
                    }
                    pos += len;
                }
                blockOff += 32768;
            }
            partial.Dispose();

            var all = new List<LevelDbRecord>();
            foreach (byte[] batch in batches)
            {
                if (batch.Length < 12) continue;
                ulong seq = BitConverter.ToUInt64(batch, 0);
                uint count = BitConverter.ToUInt32(batch, 8);
                int pos = 12;
                for (uint i = 0; i < count && pos < batch.Length; i++)
                {
                    byte recType = batch[pos++];
                    int kLen = (int)ReadVarint(batch, ref pos);
                    if (kLen < 0 || pos + kLen > batch.Length) break;
                    byte[] userKey = new byte[kLen];
                    Buffer.BlockCopy(batch, pos, userKey, 0, kLen);
                    pos += kLen;

                    if (recType == 1)
                    {
                        int vLen = (int)ReadVarint(batch, ref pos);
                        if (vLen < 0 || pos + vLen > batch.Length) break;
                        byte[] val = new byte[vLen];
                        Buffer.BlockCopy(batch, pos, val, 0, vLen);
                        pos += vLen;

                        all.Add(new LevelDbRecord
                        {
                            UserKey = userKey,
                            Value = val,
                            Deleted = false,
                            Seq = seq++
                        });
                    }
                    else if (recType == 0)
                    {
                        all.Add(new LevelDbRecord
                        {
                            UserKey = userKey,
                            Value = new byte[0],
                            Deleted = true,
                            Seq = seq++
                        });
                    }
                }
            }

            return all;
        }
    }
}
