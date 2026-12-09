using System.Runtime.InteropServices;
using System.Text;
using Rat.Core;

namespace Rat.Platform;

/// <summary>
/// Writes an access violation inside SDL or the GPU driver stack to the log (and crash_log.txt) as it happens: the
/// faulting module and offset, the address touched, registers, the code bytes, native return addresses on the stack,
/// and what the game was doing (<see cref="Context"/>). .NET's own report names only the P/Invoke it was in.
/// Windows x64 only; costs nothing until a fault.
/// <para>The vectored handler Windows calls is a few bytes of machine code, not C#: Windows calls it for every
/// exception on every thread, including faults in managed code (the runtime's null checks), and entering C# from
/// one of those kills the runtime (0x80131506). The stub passes on anything but an access violation whose address
/// lies in one of the native modules listed at install, and only then jumps to the C# reporter: such a thread is
/// inside a P/Invoke, where calling back into C# is allowed.</para>
/// </summary>
public static unsafe class NativeCrashLog
{
    /// <summary>What the game was doing, appended to the report (the GPU's last draw).</summary>
    public static Func<string> Context;

    // Drivers sometimes raise and handle access violations of their own, and a vectored handler sees those too
    // (first chance): report a few, each saying so.
    private const int MaxReports = 5;
    private static int _reports;

    // Modules whose faults are reported (name prefixes, lower case): SDL and the graphics stack beneath it.
    private static readonly string[] Watched = ["sdl3", "d3d12", "dxgi", "vulkan-1", "nvwgf2um", "nvoglv", "nvgpucomp", "amdxc", "amdvlk", "atiumd", "igd12", "igvk", "igxelp"];

    public static void Install()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        try
        {
            var ranges = WatchedRanges();
            if (ranges.Count == 0) return;
            var stub = BuildStub(ranges, (ulong)(delegate* unmanaged<ExceptionPointers*, int>)&OnException);
            if (AddVectoredExceptionHandler(1, stub) == IntPtr.Zero) Log.Warn("native crash log: handler not installed");
            else Log.Info($"native crash log: watching {string.Join(", ", ranges.Select(r => r.Name))}");
        }
        catch (Exception e)
        {
            Log.Warn("native crash log: " + e.Message);
        }
    }

    private static List<(string Name, ulong Start, ulong End)> WatchedRanges()
    {
        var result = new List<(string, ulong, ulong)>();
        var modules = new IntPtr[1024];
        uint needed;
        fixed (IntPtr* m = modules)
            if (K32EnumProcessModules(GetCurrentProcess(), m, (uint)(modules.Length * sizeof(IntPtr)), &needed) == 0) return result;
        var buf = stackalloc char[260];
        for (int i = 0; i < Math.Min(modules.Length, (int)(needed / sizeof(IntPtr))); i++)
        {
            uint n = GetModuleFileNameW(modules[i], buf, 260);
            string name = Path.GetFileName(new string(buf, 0, (int)n)).ToLowerInvariant();
            if (!Watched.Any(name.StartsWith) || NativeModule((void*)modules[i]) == null) continue;   // not SDL3-CS (managed)
            ModuleInfo info;
            if (K32GetModuleInformation(GetCurrentProcess(), modules[i], &info, (uint)sizeof(ModuleInfo)) == 0) continue;
            result.Add((name, (ulong)info.Base, (ulong)info.Base + info.Size));
        }
        return result;
    }

    /// <summary>x64 code: if the exception is an access violation at an address inside one of
    /// <paramref name="ranges"/>, jump to <paramref name="target"/> (same arguments); otherwise return 0
    /// (EXCEPTION_CONTINUE_SEARCH) without touching anything managed.</summary>
    private static IntPtr BuildStub(List<(string Name, ulong Start, ulong End)> ranges, ulong target)
    {
        var c = new List<byte>();
        void Bytes(params byte[] b) => c.AddRange(b);
        void Imm64(ulong v) => c.AddRange(BitConverter.GetBytes(v));
        var toReturn = new List<int>();
        var toHit = new List<int>();

        Bytes(0x48, 0x8B, 0x01);                          // mov rax, [rcx]          EXCEPTION_RECORD*
        Bytes(0x81, 0x38, 0x05, 0x00, 0x00, 0xC0);        // cmp dword [rax], 0xC0000005
        Bytes(0x0F, 0x85); toReturn.Add(c.Count); Bytes(0, 0, 0, 0);   // jne ret0
        Bytes(0x48, 0x8B, 0x50, 0x10);                    // mov rdx, [rax+0x10]     ExceptionAddress
        foreach (var r in ranges)
        {
            Bytes(0x49, 0xB8); Imm64(r.Start);            // mov r8, start
            Bytes(0x4C, 0x39, 0xC2);                      // cmp rdx, r8
            Bytes(0x72, 0x13);                            // jb next range (skips the 19 bytes below)
            Bytes(0x49, 0xB8); Imm64(r.End);              // mov r8, end
            Bytes(0x4C, 0x39, 0xC2);                      // cmp rdx, r8
            Bytes(0x0F, 0x82); toHit.Add(c.Count); Bytes(0, 0, 0, 0);  // jb hit
        }
        int ret0 = c.Count;
        Bytes(0x31, 0xC0, 0xC3);                          // xor eax, eax; ret
        int hit = c.Count;
        Bytes(0x48, 0xB8); Imm64(target);                 // mov rax, target
        Bytes(0xFF, 0xE0);                                // jmp rax
        var code = c.ToArray();
        void Patch(int at, int to) => BitConverter.TryWriteBytes(code.AsSpan(at, 4), to - (at + 4));
        foreach (var at in toReturn) Patch(at, ret0);
        foreach (var at in toHit) Patch(at, hit);

        const uint Commit = 0x1000, Reserve = 0x2000, ReadWrite = 0x04, ExecuteRead = 0x20;
        var mem = VirtualAlloc(IntPtr.Zero, (nuint)code.Length, Commit | Reserve, ReadWrite);
        if (mem == IntPtr.Zero) throw new InvalidOperationException("VirtualAlloc failed");
        Marshal.Copy(code, 0, mem, code.Length);
        uint old;
        if (VirtualProtect(mem, (nuint)code.Length, ExecuteRead, &old) == 0) throw new InvalidOperationException("VirtualProtect failed");
        FlushInstructionCache(GetCurrentProcess(), mem, (nuint)code.Length);
        return mem;
    }

    private const int ContinueSearch = 0;

    [UnmanagedCallersOnly]
    private static int OnException(ExceptionPointers* p)
    {
        if (Interlocked.Increment(ref _reports) > MaxReports) return ContinueSearch;
        try
        {
            Log.WriteCrash(Report(p->Record, (byte*)p->Context));
        }
        catch
        {
            // A report that fails must not hide the crash itself.
        }
        return ContinueSearch;
    }

    private static string Report(ExceptionRecord* rec, byte* ctx)
    {
        var s = new StringBuilder();
        string access = rec->Parameters > 1 ? rec->Info[0] switch { 0 => "reading", 1 => "writing", 8 => "executing", _ => "touching" } : "touching";
        s.Append($"NATIVE CRASH (first chance: fatal if the game stopped here): access violation in {Where(rec->Address)} ");
        s.Append(rec->Parameters > 1 ? $"{access} 0x{rec->Info[1]:X}" : "(no address)").Append('\n');

        // CONTEXT (x64): general registers from 0x78.
        string[] names = ["rax", "rcx", "rdx", "rbx", "rsp", "rbp", "rsi", "rdi", "r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15"];
        s.Append("  registers:");
        for (int i = 0; i < names.Length; i++) s.Append($" {names[i]}=0x{*(ulong*)(ctx + 0x78 + i * 8):X}");
        s.Append('\n');

        var rip = (byte*)rec->Address;
        s.Append("  code at fault:");
        for (int i = -16; i < 16; i++) s.Append(i == 0 ? " |" : " ").Append(rip[i].ToString("X2"));
        s.Append('\n');

        // Return addresses into native modules among the stack slots above the fault: the native caller chain, roughly.
        var rsp = (ulong*)*(ulong*)(ctx + 0x98);
        ulong low, high;
        GetCurrentThreadStackLimits(&low, &high);
        int slots = (ulong)rsp >= low && (ulong)rsp < high ? (int)Math.Min(2048, (high - (ulong)rsp) / 8) : 0;
        s.Append("  native addresses on the stack:");
        int found = 0;
        for (int i = 0; i < slots && found < 24; i++)
            if (NativeModule((void*)rsp[i]) is { } m)
            {
                s.Append($" {m.Name}+0x{rsp[i] - (ulong)m.Base:X}");
                found++;
            }
        s.Append('\n');
        if (Context != null) s.Append("  ").Append(Context()).Append('\n');
        return s.ToString();
    }

    private static string Where(void* address) =>
        NativeModule(address) is { } m ? $"{m.Name}+0x{(ulong)address - (ulong)m.Base:X}" : $"0x{(ulong)address:X}";

    /// <summary>The module holding <paramref name="address"/> if it's native code (not the exe, the .NET runtime or
    /// a managed assembly), else null.</summary>
    private static (IntPtr Base, string Name)? NativeModule(void* address)
    {
        const uint FromAddress = 4, UnchangedRefcount = 2;
        IntPtr module;
        if (GetModuleHandleExW(FromAddress | UnchangedRefcount, address, &module) == 0) return null;
        if (module == GetModuleHandleW(null)) return null;
        var pe = (byte*)module;
        int nt = *(int*)(pe + 0x3C);
        if (*(ushort*)(pe + nt + 0x18) == 0x20B && *(uint*)(pe + nt + 0x18 + 0x70 + 14 * 8) != 0) return null;   // CLR header
        var buf = stackalloc char[260];
        uint n = GetModuleFileNameW(module, buf, 260);
        string name = Path.GetFileName(new string(buf, 0, (int)n));
        if (name.Equals("coreclr.dll", StringComparison.OrdinalIgnoreCase) || name.Equals("clrjit.dll", StringComparison.OrdinalIgnoreCase)) return null;
        return (module, name);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExceptionPointers
    {
        public ExceptionRecord* Record;
        public void* Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExceptionRecord
    {
        public uint Code, Flags;
        public ExceptionRecord* Inner;
        public void* Address;
        public uint Parameters;
        public fixed ulong Info[15];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ModuleInfo
    {
        public IntPtr Base;
        public uint Size;
        public IntPtr Entry;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr AddVectoredExceptionHandler(uint first, IntPtr handler);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern int K32EnumProcessModules(IntPtr process, IntPtr* modules, uint size, uint* needed);

    [DllImport("kernel32.dll")]
    private static extern int K32GetModuleInformation(IntPtr process, IntPtr module, ModuleInfo* info, uint size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr VirtualAlloc(IntPtr address, nuint size, uint type, uint protect);

    [DllImport("kernel32.dll")]
    private static extern int VirtualProtect(IntPtr address, nuint size, uint protect, uint* old);

    [DllImport("kernel32.dll")]
    private static extern int FlushInstructionCache(IntPtr process, IntPtr address, nuint size);

    [DllImport("kernel32.dll")]
    private static extern void GetCurrentThreadStackLimits(ulong* low, ulong* high);

    [DllImport("kernel32.dll")]
    private static extern int GetModuleHandleExW(uint flags, void* address, IntPtr* module);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(char* name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetModuleFileNameW(IntPtr module, char* buffer, uint size);
}
