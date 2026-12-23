// DrawLimitRaise 1.0.1 (SharpPluginLoader 2.0.0, MHW:IB 15.23 = build 421810).
//
// Purpose: stop a crash in the Guiding Lands when the game's draw list overflows. Every frame the unit manager sMhUnit
// ([exe+0x51238C8]) builds a draw list:
//   sMhUnit+0x3DDE70 unit*[]  (limit u32 at +0x3DDE78)
//   sMhUnit+0x3DDE80/90/A0 three job lists of 0x20-byte entries (limits at +0x3DDE88/98/A8)
//   counts at +0x3DDEB0/B4/B8
// The code that creates sMhUnit allocates all four lists for 10000 entries, and the code that fills them does not check
// the limit. On a heavily modded game, crash dumps of Guiding Lands crashes had 10014..10094 entries.
//
// What this plugin does:
// - In OnPreMain (before WinMain, so before sMhUnit is created) it changes four 32-bit numbers inside the code that
//   creates the lists, in memory only (the exe file is not changed). The two code spots are Sites[0] and Sites[1]
//   below (their start bytes are the patterns Orig):
//     Sites[0] + SizeOff  "mov edx,0x13880"            -> Entries*8      (bytes allocated for the unit list)
//     Sites[0] + CapOff   "mov [rbx+0x3DDE78],0x2710"  -> Entries        (limit of the unit list)
//     Sites[1] + SizeOff  "mov edx,0x4E200"            -> Entries*0x20   (bytes allocated for each job list, used 3 times in a loop)
//     Sites[1] + CapOff   "mov [rdi-4],0x2710"         -> Entries        (limit of each job list)
//   It refuses (and changes nothing) unless: the exe is build 421810 (PE timestamp 0x66D13CB6), sMhUnit is not built
//   yet ([exe+0x51238C8] == 0), both code spots hold the expected bytes at exactly these addresses, and the code section
//   holding them contains each byte pattern exactly once. The four writes are all-or-nothing: if anything fails after
//   a write started, the original bytes are written back. Afterwards the old page protection is put back; if that
//   fails, it is logged as an error (SplError in OnPreMain, SplWarn again in OnLoad) even when the four numbers were
//   written correctly.
// - In OnWinMain and OnLoad it only reads: sMhUnit, the four limits and the list pointers, and logs whether the limits
//   equal Entries. OnLoad writes a warning when the patch was written but the limits are not Entries.
// No game function is called. All reads go through ReadProcessMemory on the own process (pseudo handle -1), and the
// only writes are the four numbers above (WriteProcessMemory on the own process after VirtualProtect).
//
// What it relies on:
// - The limit fields (+0x3DDE78/88/98/A8) are only written, never read; the counts are used as 64-bit indexes.
// - The renderer's other fixed per-frame draw budgets are not checked by the game either, but they do not depend on
//   the number 10000; they are not changed here. Keep them in mind before raising MaxEntries.
// - The lists are freed without a size, so a larger allocation does not affect freeing them.
// - It adds no check of its own: more entries than Entries still overflow the lists as before.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Configuration;

namespace DrawLimitRaise
{
    public class Config : IConfig
    {
        public string Name { get; set; } = "DrawLimitRaise";
        public string Version { get; set; } = "1";
        // false = nothing is changed (the start-up lines are still written). Read once at game start.
        public bool Enabled { get; set; } = true;
        // Size of the draw list. 10000..30000, rounded to a multiple of 1000. 10000 = the game's own value = no patch.
        public int Entries { get; set; } = 20000;
        // true = also write the own log file (nativePC\plugins\CSharp\DrawLimitRaise\logs\). false (the default) = no log
        // file or folder; the few lines in SharpPluginLoader.log are still written.
        public bool WriteLog { get; set; } = false;
    }

    // sMhUnit + 0x3DDE70 .. +0x3DDEC0
    [StructLayout(LayoutKind.Explicit, Size = 0x50)]
    internal struct DrawHeader
    {
        [FieldOffset(0x00)] public long UnitArr;
        [FieldOffset(0x08)] public uint UnitCap;
        [FieldOffset(0x0C)] public uint UnitAlloc;
        [FieldOffset(0x10)] public long Job0;
        [FieldOffset(0x18)] public uint Cap0;
        [FieldOffset(0x1C)] public uint Word0;
        [FieldOffset(0x20)] public long Job1;
        [FieldOffset(0x28)] public uint Cap1;
        [FieldOffset(0x2C)] public uint Word1;
        [FieldOffset(0x30)] public long Job2;
        [FieldOffset(0x38)] public uint Cap2;
        [FieldOffset(0x3C)] public uint Word2;
        [FieldOffset(0x40)] public uint All;
        [FieldOffset(0x44)] public uint F2;
        [FieldOffset(0x48)] public uint F8;
        [FieldOffset(0x4C)] public byte UseDrawList;
    }

    // One code spot in the code that creates the lists: the original bytes, where the size and the limit numbers are,
    // and the entry size.
    internal sealed class Site
    {
        public string Name;
        public long Rva;
        public byte[] Orig;
        public int SizeOff;     // offset of the imm32 "bytes to allocate" inside Orig
        public int CapOff;      // offset of the imm32 "limit" inside Orig
        public int EntrySize;   // bytes per entry
    }

    internal sealed class Write4
    {
        public string What;
        public long Addr;
        public byte[] Old;
        public byte[] New;
    }

    public unsafe class Plugin : IPlugin
    {
        public string Name => "DrawLimitRaise";
        public string Author => "LoneWolfYamamoto";
        private const string Ver = "1.0.1";
        private const uint Build421810 = 0x66D13CB6;
        private const long UnitPtrRva = 0x51238C8;              // static pointer to the sMhUnit instance
        private const int OffDraw = 0x3DDE70;                   // DrawHeader
        private const int GameEntries = 10000, MinEntries = 10000, MaxEntries = 30000, Step = 1000;
        private const uint PAGE_EXECUTE_READWRITE = 0x40;
        private const uint IMAGE_SCN_MEM_EXECUTE = 0x20000000;

        // Start bytes of the two code spots that allocate the draw lists (15.23, build 421810). Each pattern occurs once
        // in the code section, at these addresses; the plugin checks this again before it writes.
        private static readonly Site[] Sites =
        {
            new Site
            {
                Name = "unit list", Rva = 0x2218695, SizeOff = 0x01, CapOff = 0x13, EntrySize = 8,
                // mov edx,0x13880 ; mov [rsp+0x28],ebp ; mov rcx,[r15+rdi*8] ; mov dword [rbx+0x3DDE78],0x2710
                Orig = new byte[] { 0xBA, 0x80, 0x38, 0x01, 0x00, 0x89, 0x6C, 0x24, 0x28, 0x49, 0x8B, 0x0C, 0xFF, 0xC7, 0x83, 0x78, 0xDE, 0x3D, 0x00, 0x10, 0x27, 0x00, 0x00 },
            },
            new Site
            {
                Name = "job lists", Rva = 0x2218717, SizeOff = 0x01, CapOff = 0x11, EntrySize = 0x20,
                // mov edx,0x4E200 ; mov [rsp+0x28],r14d ; mov rcx,[r15+rsi*8] ; mov dword [rdi-4],0x2710
                Orig = new byte[] { 0xBA, 0x00, 0xE2, 0x04, 0x00, 0x44, 0x89, 0x74, 0x24, 0x28, 0x49, 0x8B, 0x0C, 0xF7, 0xC7, 0x47, 0xFC, 0x10, 0x27, 0x00, 0x00 },
            },
        };

        private Config _config;
        private bool _configBad;            // the config file could not be read: nothing is patched
        private int _entries = GameEntries; // Entries after clamping and rounding
        private long _exe;
        private uint _stamp;
        private bool _stampOk;
        private bool _patched;             // the four numbers were written in this game session by this instance
        private string _protectProblem;    // non-null: the old protection of a patched code page could not be put back
        private string _notPatched = "OnPreMain did not run in this load; was the plugin reloaded while the game runs?";

        // ---------- memory access on the own process ----------
        [DllImport("kernel32.dll", SetLastError = false)]
        private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, void* buffer, nint size, out nint done);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteProcessMemory(IntPtr process, IntPtr address, void* buffer, nint size, out nint done);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualProtect(IntPtr address, nint size, uint newProtect, out uint oldProtect);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushInstructionCache(IntPtr process, IntPtr address, nint size);
        private static readonly IntPtr Self = new(-1); // GetCurrentProcess() pseudo handle

        private static bool Plausible(long p) => p >= 0x10000 && p < 0x7FFF_FFFF_0000 && (p & 7) == 0;

        private static bool TryRead<T>(long address, out T value) where T : unmanaged
        {
            value = default;
            if (address < 0x10000 || address >= 0x7FFF_FFFF_0000) return false;
            T v;
            if (!ReadProcessMemory(Self, new IntPtr(address), &v, sizeof(T), out var n) || n != sizeof(T)) return false;
            value = v;
            return true;
        }

        private static bool TryReadBytes(long address, byte[] buf, int len)
        {
            if (address < 0x10000 || address >= 0x7FFF_FFFF_0000 || len <= 0 || len > buf.Length) return false;
            fixed (byte* p = buf)
            {
                return ReadProcessMemory(Self, new IntPtr(address), p, len, out var n) && n == len;
            }
        }

        private static byte[] ReadBytes(long address, int len)
        {
            var b = new byte[len];
            return TryReadBytes(address, b, len) ? b : null;
        }

        private static bool BytesAre(long address, byte[] expected)
        {
            var b = ReadBytes(address, expected.Length);
            return b != null && b.AsSpan().SequenceEqual(expected);
        }

        private static bool WriteBytes(long address, byte[] bytes, out int error)
        {
            error = 0;
            fixed (byte* p = bytes)
            {
                if (WriteProcessMemory(Self, new IntPtr(address), p, bytes.Length, out var n) && n == bytes.Length) return true;
            }
            error = Marshal.GetLastPInvokeError();
            return false;
        }

        private static string Hex(byte[] b) => b == null ? "(could not read)" : string.Join(" ", b.Select(x => x.ToString("X2")));
        private static string N(long v) => v.ToString("N0", CultureInfo.InvariantCulture);

        // ---------- logs ----------
        // Lines written before the config is read are kept and written once WriteLog is known.
        private readonly object _logLock = new();
        private readonly List<string> _pending = new();
        private StreamWriter _w;
        private string _logPath;
        private bool _logDecided;

        private void OpenLog()
        {
            if (_w != null) return;
            try
            {
                var exe = Process.GetCurrentProcess().MainModule?.FileName;
                var root = exe != null ? Path.GetDirectoryName(exe) : Environment.CurrentDirectory;
                var dir = Path.Combine(root, "nativePC", "plugins", "CSharp", "DrawLimitRaise", "logs");
                Directory.CreateDirectory(dir);
                _logPath = Path.Combine(dir, $"DrawLimitRaise_{DateTime.Now:yyyy-MM-dd_HHmmss}.log");
                var fs = new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _w = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch { _w = null; }
        }

        private void Write(string s)
        {
            lock (_logLock)
            {
                try
                {
                    var line = $"{DateTime.Now:HH:mm:ss.fff} {s}";
                    if (!_logDecided) { _pending.Add(line); return; }
                    _w?.WriteLine(line);
                }
                catch { }
            }
        }

        // Called once the config is known: opens the own log (or not) and writes the kept lines.
        private void DecideLog()
        {
            lock (_logLock)
            {
                if (_logDecided) return;
                _logDecided = true;
                try
                {
                    if (_config != null && _config.WriteLog)
                    {
                        OpenLog();
                        foreach (var l in _pending) _w?.WriteLine(l);
                    }
                }
                catch { }
                _pending.Clear();
            }
        }

        private static void SplInfo(string s) { try { Log.Info("[DrawLimitRaise] " + s); } catch { } }
        private static void SplWarn(string s) { try { Log.Warn("[DrawLimitRaise] " + s); } catch { } }
        private static void SplError(string s) { try { Log.Error("[DrawLimitRaise] " + s); } catch { } }

        // ---------- config ----------
        private void LoadConfig()
        {
            if (_config != null) return;
            bool readOk = true;
            try { _config = ConfigManager.GetConfig<Config>(this) ?? new Config(); }
            catch (Exception e)
            {
                readOk = false;
                _configBad = true;
                _config = new Config();
                Write($"could not read DrawLimitRaise.json ({e.GetType().Name}: {e.Message}); nothing will be changed in this session");
                SplWarn($"could not read DrawLimitRaise.json ({e.Message}); nothing will be changed in this session");
            }
            if (readOk)
            {
                try { ConfigManager.SaveConfig<Config>(this); } // writes the file with defaults on first run, adds missing items
                catch (Exception e) { Write($"could not write DrawLimitRaise.json (read-only?), the values read are used: {e.Message}"); }
            }
            // Take the config out of SharpPluginLoader's cache: when it unloads a plugin it re-saves the cached config
            // typed as IConfig, which would cut the file down to Name and Version. This plugin never saves it again.
            try
            {
                var f = typeof(ConfigManager).GetField("Configs", BindingFlags.NonPublic | BindingFlags.Static);
                if (f?.GetValue(null) is System.Collections.IDictionary d)
                {
                    var key = Author + ":" + Name;
                    if (d.Contains(key)) d.Remove(key);
                }
                else
                {
                    const string msg = "SharpPluginLoader's config cache (ConfigManager.Configs) was not found (another SharpPluginLoader version?); " +
                                       "SharpPluginLoader may cut DrawLimitRaise.json down to Name and Version when the game closes";
                    Write(msg);
                    SplWarn(msg);
                }
            }
            catch (Exception e)
            {
                Write($"could not take DrawLimitRaise.json out of SharpPluginLoader's config cache: {e.Message}");
                SplWarn($"could not take DrawLimitRaise.json out of SharpPluginLoader's config cache: {e.Message}");
            }

            int raw = _config.Entries;
            int v = Math.Clamp(raw, MinEntries, MaxEntries);
            if (v != raw) Write($"Entries {raw} is outside {MinEntries}..{MaxEntries}; {v} is used");
            int r = (int)(Math.Round(v / (double)Step, MidpointRounding.AwayFromZero) * Step);
            if (r != v) Write($"Entries {v} is not a multiple of {Step}; {r} is used");
            _entries = r;
            DecideLog();
        }

        // ---------- exe checks ----------
        private void FindExe()
        {
            if (_exe != 0) return;
            try
            {
                var m = Process.GetCurrentProcess().MainModule;
                if (m != null) _exe = m.BaseAddress.ToInt64();
            }
            catch { _exe = 0; }
            if (_exe != 0 && TryRead(_exe + 0x3C, out int lfanew) && lfanew > 0 && lfanew < 0x1000 && TryRead(_exe + lfanew + 8, out uint ts))
                _stamp = ts;
            _stampOk = _stamp == Build421810;
        }

        private static double SecondsSinceStart()
        {
            try { return (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds; } catch { return -1; }
        }

        // The section of the loaded exe that holds both code spots (from the PE header in memory).
        private bool FindCodeSection(out string name, out long va, out long size, out uint chars, out string why)
        {
            name = null; va = size = 0; chars = 0; why = null;
            if (!TryRead(_exe + 0x3C, out int lfanew) || lfanew <= 0 || lfanew >= 0x1000) { why = "could not read the PE header"; return false; }
            if (!TryRead(_exe + lfanew, out uint sig) || sig != 0x4550) { why = "no PE signature in memory"; return false; }
            if (!TryRead(_exe + lfanew + 6, out ushort nsec) || !TryRead(_exe + lfanew + 20, out ushort optSize) || nsec == 0 || nsec > 96)
            { why = "could not read the section count"; return false; }
            long table = _exe + lfanew + 24 + optSize;
            long lo = Sites.Min(s => s.Rva), hi = Sites.Max(s => s.Rva + s.Orig.Length);
            var all = new StringBuilder();
            for (int i = 0; i < nsec; i++)
            {
                var h = ReadBytes(table + i * 40L, 40);
                if (h == null) { why = $"could not read section header {i}"; return false; }
                string n = Encoding.ASCII.GetString(h, 0, 8).TrimEnd('\0');
                uint vsize = BitConverter.ToUInt32(h, 8), vaddr = BitConverter.ToUInt32(h, 12), ch = BitConverter.ToUInt32(h, 36);
                all.Append($" {n}@0x{vaddr:X}+0x{vsize:X}");
                if (vaddr <= lo && hi <= (long)vaddr + vsize)
                {
                    name = n; va = vaddr; size = vsize; chars = ch;
                }
            }
            if (name == null) { why = "no section holds both code spots; sections:" + all; return false; }
            if ((chars & IMAGE_SCN_MEM_EXECUTE) == 0) { why = $"section {name} that holds the code spots is not marked executable (flags 0x{chars:X8})"; return false; }
            return true;
        }

        // Counts every place of each pattern in [exe+va, exe+va+size). Reads 4 MB at a time.
        private bool ScanSection(long va, long size, out List<long>[] hits, out string why, out long ms)
        {
            var sw = Stopwatch.StartNew();
            hits = Sites.Select(_ => new List<long>()).ToArray();
            why = null;
            const int Chunk = 4 << 20;
            int overlap = Sites.Max(s => s.Orig.Length) - 1;
            var buf = new byte[Chunk + overlap];
            int failed = 0;
            long firstFail = -1;
            for (long off = 0; off < size; off += Chunk)
            {
                int len = (int)Math.Min(Chunk + overlap, size - off);
                if (!TryReadBytes(_exe + va + off, buf, len))
                {
                    if (failed++ == 0) firstFail = va + off;
                    continue;
                }
                var span = new ReadOnlySpan<byte>(buf, 0, len);
                for (int k = 0; k < Sites.Length; k++)
                {
                    var pat = Sites[k].Orig;
                    int from = 0;
                    var p = new ReadOnlySpan<byte>(pat);
                    while (from <= len - pat.Length)
                    {
                        int i = span.Slice(from).IndexOf(p);
                        if (i < 0) break;
                        int at = from + i;
                        if (at < Chunk) hits[k].Add(va + off + at); // a hit in the overlap is counted by the next piece
                        if (hits[k].Count > 16) break;
                        from = at + 1;
                    }
                }
            }
            ms = sw.ElapsedMilliseconds;
            if (failed > 0) { why = $"{failed} piece(s) of 4 MB of the code section could not be read (first at exe+0x{firstFail:X})"; return false; }
            return true;
        }

        // What a code spot holds now: the game's own 10000, a raised number, or something else.
        private static string SiteState(long exe, Site s, out uint limit)
        {
            limit = 0;
            var b = ReadBytes(exe + s.Rva, s.Orig.Length);
            if (b == null) return "could not read";
            for (int i = 0; i < b.Length; i++)
            {
                bool inImm = (i >= s.SizeOff && i < s.SizeOff + 4) || (i >= s.CapOff && i < s.CapOff + 4);
                if (!inImm && b[i] != s.Orig[i]) return "DIFFERENT code: " + Hex(b);
            }
            uint size = BitConverter.ToUInt32(b, s.SizeOff), cap = BitConverter.ToUInt32(b, s.CapOff);
            if ((ulong)cap * (uint)s.EntrySize != size) return $"numbers do not fit together (size 0x{size:X}, limit {cap}): " + Hex(b);
            limit = cap;
            return cap == GameEntries ? "the game's own 10000" : $"raised to {cap}";
        }

        private string SitesNow()
        {
            var sb = new StringBuilder();
            foreach (var s in Sites)
            {
                if (sb.Length > 0) sb.Append("; ");
                sb.Append($"{s.Name} code at exe+0x{s.Rva:X}: {SiteState(_exe, s, out _)}");
            }
            return sb.ToString();
        }

        // ---------- OnPreMain: the patch ----------
        private void PreMain()
        {
            LoadConfig();
            FindExe();
            Write($"DrawLimitRaise {Ver} OnPreMain ({SecondsSinceStart().ToString("0.0", CultureInfo.InvariantCulture)} s after the game started): " +
                  $"Enabled={_config.Enabled}, Entries={_config.Entries} (used: {_entries}), WriteLog={_config.WriteLog}, " +
                  $"exe=0x{_exe:X}, timestamp=0x{_stamp:X8}");
            string reason = PreMainChecks(out long scanMs);
            if (reason != null)
            {
                _notPatched = reason;
                Write($"NOT PATCHED: {reason}. Nothing was changed.");
                SplWarn($"{Ver}: not patched: {reason}. Nothing was changed.");
                return;
            }
            Write($"all checks passed (code section scan took {scanMs} ms); writing the four numbers for {_entries} entries");
            if (Patch(out string report, out string protectProblem))
            {
                _patched = true;
                _notPatched = null;
                _protectProblem = protectProblem;
                long before = (long)GameEntries * 8 + 3L * GameEntries * 0x20, after = (long)_entries * 8 + 3L * _entries * 0x20;
                Write($"PATCHED to {_entries}: {report}");
                Write($"memory: the four lists will take {N(after)} bytes instead of {N(before)} (+{N(after - before)})");
                Write("read back: " + string.Join("; ", Sites.Select(s => $"exe+0x{s.Rva:X} {Hex(ReadBytes(_exe + s.Rva, s.Orig.Length))}")));
                string done = $"{Ver}: OnPreMain patched the draw list limit 10000 -> {_entries} (+{N(after - before)} bytes)";
                if (protectProblem == null) SplInfo(done);
                else
                {
                    // The reason goes into the SPL line itself: with WriteLog=false there is no own log file.
                    string msg = $"{done}, but ERROR: the page protection could not be restored: {protectProblem}. " +
                                 "The four numbers are written and read back correctly; only the protection of the code page is not back.";
                    Write(msg);
                    SplError(msg);
                }
            }
            else
            {
                _notPatched = "the patch failed: " + report;
                Write($"NOT PATCHED: {report}");
                Write("bytes now: " + string.Join("; ", Sites.Select(s => $"exe+0x{s.Rva:X} {Hex(ReadBytes(_exe + s.Rva, s.Orig.Length))}")));
                SplError($"{Ver}: the patch failed: {report}");
            }
        }

        // null = all checks passed; otherwise the reason not to patch.
        private string PreMainChecks(out long scanMs)
        {
            scanMs = 0;
            if (_configBad) return "DrawLimitRaise.json could not be read";
            if (!_config.Enabled) return "Enabled is false";
            if (_entries == GameEntries) return "Entries is 10000, the game's own value";
            if (_exe == 0) return "the exe base address is not known";
            if (!_stampOk) return $"the exe timestamp is 0x{_stamp:X8}, not 0x{Build421810:X8} (build 421810)";
            if (!TryRead(_exe + UnitPtrRva, out long u)) return $"sMhUnit [exe+0x{UnitPtrRva:X}] could not be read";
            if (u != 0) return $"sMhUnit [exe+0x{UnitPtrRva:X}] is already built (0x{u:X}); it is too late to raise the limit";
            foreach (var s in Sites)
            {
                var b = ReadBytes(_exe + s.Rva, s.Orig.Length);
                if (b == null) return $"the {s.Name} code at exe+0x{s.Rva:X} could not be read";
                if (!b.AsSpan().SequenceEqual(s.Orig)) return $"the {s.Name} code at exe+0x{s.Rva:X} is not the expected one ({SiteState(_exe, s, out _)}; expected {Hex(s.Orig)})";
                // sanity of the table itself
                if (BitConverter.ToUInt32(s.Orig, s.SizeOff) != (uint)(GameEntries * s.EntrySize) || BitConverter.ToUInt32(s.Orig, s.CapOff) != GameEntries)
                    return $"internal table error for the {s.Name} code";
            }
            if (!FindCodeSection(out var name, out long va, out long size, out uint chars, out var why)) return why;
            if (!ScanSection(va, size, out var hits, out why, out scanMs)) return why;
            var sb = new StringBuilder($"code section {name} exe+0x{va:X} size 0x{size:X} (flags 0x{chars:X8}) read in {scanMs} ms:");
            string bad = null;
            for (int k = 0; k < Sites.Length; k++)
            {
                var h = hits[k];
                sb.Append($" {Sites[k].Name} pattern {h.Count} hit(s){(h.Count > 0 ? " at " + string.Join(",", h.Take(5).Select(x => $"exe+0x{x:X}")) : "")};");
                if (h.Count != 1 || h[0] != Sites[k].Rva)
                    bad ??= $"the {Sites[k].Name} pattern is found {h.Count} time(s) in {name}, expected exactly once at exe+0x{Sites[k].Rva:X}";
            }
            Write(sb.ToString());
            if (bad != null) return bad;
            // last check right before writing
            if (!TryRead(_exe + UnitPtrRva, out u)) return "sMhUnit could not be read again right before the write";
            if (u != 0) return $"sMhUnit became 0x{u:X} during the checks";
            return null;
        }

        private static byte[] U32(uint v) => BitConverter.GetBytes(v);

        // All-or-nothing: make the page(s) writable, write the four numbers, read them back; if anything fails after
        // the first write started, write the original bytes back. Then the old page protection is put back.
        // (If even the byte restore failed, the limit fields are never read by the game, so a half-written state would
        // only change how much memory is allocated; it is still logged as an error.)
        // protectProblem is null when every page got its old protection back, otherwise it says which page did not.
        // It is independent of the return value: the four numbers can be written correctly while a page stays
        // writable, and the caller must then log an error although the patch itself worked.
        private bool Patch(out string report, out string protectProblem)
        {
            var ws = new List<Write4>();
            foreach (var s in Sites)
            {
                long a = _exe + s.Rva;
                ws.Add(new Write4 { What = $"{s.Name} size", Addr = a + s.SizeOff, Old = s.Orig.AsSpan(s.SizeOff, 4).ToArray(), New = U32((uint)(_entries * s.EntrySize)) });
                ws.Add(new Write4 { What = $"{s.Name} limit", Addr = a + s.CapOff, Old = s.Orig.AsSpan(s.CapOff, 4).ToArray(), New = U32((uint)_entries) });
            }
            var pages = ws.SelectMany(w => new[] { w.Addr & ~0xFFFL, (w.Addr + 3) & ~0xFFFL }).Distinct().OrderBy(p => p).ToList();
            var changed = new List<(long page, uint old)>();
            var sb = new StringBuilder();
            var notBack = new StringBuilder(); // pages whose old protection could not be put back
            string fail = null;
            bool started = false;
            try
            {
                foreach (var p in pages)
                {
                    if (!VirtualProtect(new IntPtr(p), 0x1000, PAGE_EXECUTE_READWRITE, out uint old))
                    { fail = $"VirtualProtect on the page exe+0x{p - _exe:X} failed (error {Marshal.GetLastPInvokeError()})"; break; }
                    changed.Add((p, old));
                }
                if (fail == null)
                    foreach (var w in ws)
                        if (!BytesAre(w.Addr, w.Old)) { fail = $"{w.What} at exe+0x{w.Addr - _exe:X} changed before the write: {Hex(ReadBytes(w.Addr, 4))}"; break; }
                if (fail == null)
                    foreach (var w in ws)
                    {
                        started = true;
                        if (!WriteBytes(w.Addr, w.New, out int err)) { fail = $"writing the {w.What} at exe+0x{w.Addr - _exe:X} failed (error {err})"; break; }
                    }
                if (fail == null)
                    foreach (var w in ws)
                        if (!BytesAre(w.Addr, w.New)) { fail = $"read-back of the {w.What} at exe+0x{w.Addr - _exe:X} gives {Hex(ReadBytes(w.Addr, 4))}"; break; }
                if (fail == null)
                    foreach (var s in Sites)
                    {
                        var exp = (byte[])s.Orig.Clone();
                        U32((uint)(_entries * s.EntrySize)).CopyTo(exp, s.SizeOff);
                        U32((uint)_entries).CopyTo(exp, s.CapOff);
                        if (!BytesAre(_exe + s.Rva, exp)) { fail = $"the {s.Name} code reads {Hex(ReadBytes(_exe + s.Rva, s.Orig.Length))}, expected {Hex(exp)}"; break; }
                    }
            }
            catch (Exception e) { fail = $"{e.GetType().Name}: {e.Message}"; }
            finally
            {
                if (fail != null && started)
                {
                    bool restored = true;
                    foreach (var w in ws)
                    {
                        try { WriteBytes(w.Addr, w.Old, out _); } catch { }
                        if (!BytesAre(w.Addr, w.Old)) restored = false;
                    }
                    fail += restored ? "; the original bytes were written back" : "; ERROR: the original bytes could NOT all be written back";
                }
                for (int i = changed.Count - 1; i >= 0; i--)
                {
                    string err = null;
                    try
                    {
                        if (!VirtualProtect(new IntPtr(changed[i].page), 0x1000, changed[i].old, out _))
                            err = $"error {Marshal.GetLastPInvokeError()}";
                    }
                    catch (Exception e) { err = $"{e.GetType().Name}: {e.Message}"; }
                    if (err != null)
                        notBack.Append($" the old protection 0x{changed[i].old:X} of the page exe+0x{changed[i].page - _exe:X} could not be put back ({err}), so that page is probably still writable (0x{PAGE_EXECUTE_READWRITE:X});");
                }
                try
                {
                    long lo = Sites.Min(s => s.Rva), hi = Sites.Max(s => s.Rva + s.Orig.Length);
                    FlushInstructionCache(Self, new IntPtr(_exe + lo), (nint)(hi - lo));
                }
                catch { }
            }
            protectProblem = notBack.Length > 0 ? notBack.ToString().Trim().TrimEnd(';') : null;
            string prot = changed.Count == 0 ? ""
                : protectProblem == null ? $" page protection restored to {string.Join(",", changed.Select(c => $"0x{c.old:X}"))}"
                : $" ERROR: page protection NOT restored: {protectProblem}";
            if (fail != null) { report = fail + (prot.Length > 0 ? ";" + prot : ""); return false; }
            foreach (var w in ws) sb.Append($" exe+0x{w.Addr - _exe:X} {Hex(w.Old)} -> {Hex(w.New)} ({w.What});");
            sb.Append(prot);
            report = sb.ToString().Trim();
            return true;
        }

        // ---------- OnWinMain / OnLoad: read only ----------
        private string ListsNow(out bool built, out bool capsOk, out bool ptrsOk)
        {
            built = capsOk = ptrsOk = false;
            if (!_stampOk) return $"exe timestamp 0x{_stamp:X8} is not build 421810, nothing is read";
            if (!TryRead(_exe + UnitPtrRva, out long u)) return $"sMhUnit [exe+0x{UnitPtrRva:X}] could not be read";
            if (u == 0) return $"sMhUnit [exe+0x{UnitPtrRva:X}] = 0x0 (not built yet)";
            built = true;
            if (!Plausible(u) || !TryRead(u + OffDraw, out DrawHeader h)) return $"sMhUnit = 0x{u:X}, but its draw list header could not be read";
            capsOk = h.UnitCap == _entries && h.Cap0 == _entries && h.Cap1 == _entries && h.Cap2 == _entries;
            ptrsOk = Plausible(h.UnitArr) && Plausible(h.Job0) && Plausible(h.Job1) && Plausible(h.Job2);
            long gap = h.Job0 - h.UnitArr - (long)h.UnitCap * 8;
            return $"sMhUnit = 0x{u:X}; limits {h.UnitCap}/{h.Cap0}/{h.Cap1}/{h.Cap2} " +
                   (capsOk ? $"(all equal Entries {_entries})" : $"(NOT all equal to Entries {_entries})") +
                   $"; lists: units 0x{h.UnitArr:X} (allocator word 0x{h.UnitAlloc:X}), jobs 0x{h.Job0:X}, 0x{h.Job1:X}, 0x{h.Job2:X}" +
                   (ptrsOk ? "" : " (A LIST POINTER IS EMPTY OR ODD)") +
                   $"; bytes from the end of the unit list to the first job list: {gap}; counts {h.All}/{h.F2}/{h.F8}; use draw list {h.UseDrawList}";
        }

        public PluginData Initialize()
        {
            try { return new PluginData(); }
            catch { return new PluginData(); }
        }

        public void OnPreMain()
        {
            try { PreMain(); }
            catch (Exception e)
            {
                // Patch() puts the original bytes back by itself; this only records the error.
                try
                {
                    if (!_patched) _notPatched = $"error in OnPreMain: {e.GetType().Name}: {e.Message}";
                    DecideLog();
                    Write($"error in OnPreMain: {e}");
                    SplError($"error in OnPreMain: {e.Message}");
                }
                catch { }
            }
        }

        public void OnWinMain()
        {
            try
            {
                LoadConfig();
                FindExe();
                Write($"OnWinMain ({SecondsSinceStart().ToString("0.0", CultureInfo.InvariantCulture)} s after the game started): " +
                      $"{ListsNow(out _, out _, out _)}; {SitesNow()}; patched in OnPreMain: {(_patched ? "yes" : "no (" + _notPatched + ")")}");
            }
            catch (Exception e)
            {
                try { Write($"error in OnWinMain: {e.GetType().Name}: {e.Message}"); SplWarn($"error in OnWinMain (read-only check): {e.Message}"); } catch { }
            }
        }

        public void OnUpdate(float deltaTime) => EmbeddedModMenu.EmbeddedMenu.Update();

        public void OnImGuiFreeRender() => EmbeddedModMenu.EmbeddedMenu.Draw();

        public void OnLoad()
        {
            EmbeddedModMenu.EmbeddedMenu.Attach(this);
            try
            {
                LoadConfig();
                FindExe();
                string lists = ListsNow(out bool built, out bool capsOk, out bool ptrsOk);
                Write($"OnLoad ({SecondsSinceStart().ToString("0.0", CultureInfo.InvariantCulture)} s after the game started): {lists}; {SitesNow()}");
                string state;
                if (_patched)
                {
                    string warn = null;
                    if (!built)
                        warn = $"WARNING: the limit was raised to {_entries} in OnPreMain, but the lists cannot be checked now ({lists})";
                    else if (!capsOk)
                        warn = $"WARNING: the limit was raised to {_entries} in OnPreMain, but the game's lists do not show it: {lists}. " +
                               "The game may have built the lists before the patch or with other code; the crash protection is NOT in effect.";
                    else if (!ptrsOk)
                        warn = $"WARNING: the limits are {_entries}, but a list pointer is empty or odd: {lists}. " +
                               "The memory for a list may not have been given; the game may crash at the first frame.";
                    state = warn ?? $"OK: the draw list now holds {_entries} entries (limits {_entries}/{_entries}/{_entries}/{_entries})";
                    if (_protectProblem != null)
                        state += $"; WARNING: the page protection of the patched code could not be restored in OnPreMain: {_protectProblem}";
                    if (warn != null) SplWarn(state);
                    else if (_protectProblem != null) SplWarn($"loaded {Ver}: {state}");
                    else SplInfo($"loaded {Ver}: {state}");
                }
                else
                {
                    state = $"not patched in this session ({_notPatched}); {(built ? (capsOk ? $"the limits equal Entries {_entries}" : $"the limits are not Entries {_entries}") : "the lists are not built")}";
                    SplInfo($"loaded {Ver}: {state}");
                }
                Write(state + (_logPath != null ? $" (log file {_logPath})" : ""));
            }
            catch (Exception e)
            {
                try { Write($"error in OnLoad: {e.GetType().Name}: {e.Message}"); SplError($"error in OnLoad: {e.Message}"); } catch { }
            }
        }

        public void OnUnload()
        {
            EmbeddedModMenu.EmbeddedMenu.Detach();
            try
            {
                try { Write("unload (the raised limit stays in memory until the game closes)"); } catch { }
                lock (_logLock)
                {
                    try { _w?.Dispose(); } catch { }
                    _w = null;
                }
            }
            catch { }
        }
    }
}
