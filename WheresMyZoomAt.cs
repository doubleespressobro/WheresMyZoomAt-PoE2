using ExileCore2;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ImGuiNET;

namespace WheresMyZoomAt;

public class WheresMyZoomAt : BaseSettingsPlugin<WheresMyZoomAtSettings>
{
    private const uint MEM_COMMIT_RESERVE = 0x3000;
    private const uint PAGE_EXECUTE_READWRITE = 0x40;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, uint size, out int read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] buffer, uint size, out int written);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, uint size, uint type, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualProtectEx(IntPtr process, IntPtr address, UIntPtr size, uint protect, out uint oldProtect);

    [DllImport("kernel32.dll")]
    private static extern bool FlushInstructionCache(IntPtr process, IntPtr address, UIntPtr size);

    private bool _isAdmin;
    private IntPtr processHandle;
    private long moduleBase;
    private long textBase;
    private byte[] text;
    private long cavePage;
    private int caveUsed;
    private readonly Dictionary<string, long> caves = new();
    private readonly Dictionary<string, (long Address, byte[] Original, byte[] Patched)> applied = new();
    private float writtenRadius;

    private byte[] Read(long address, int size)
    {
        var buffer = new byte[size];
        return ReadProcessMemory(processHandle, (IntPtr)address, buffer, (uint)size, out var read) && read == size
            ? buffer
            : null;
    }

    private bool Write(long address, byte[] bytes) =>
        WriteProcessMemory(processHandle, (IntPtr)address, bytes, (uint)bytes.Length, out var written)
        && written == bytes.Length;

    private bool WriteCode(long address, byte[] bytes)
    {
        var size = (UIntPtr)bytes.Length;
        if (!VirtualProtectEx(processHandle, (IntPtr)address, size, PAGE_EXECUTE_READWRITE, out var old)) return false;
        var ok = Write(address, bytes);
        VirtualProtectEx(processHandle, (IntPtr)address, size, old, out _);
        FlushInstructionCache(processHandle, (IntPtr)address, size);
        return ok;
    }

    private bool InitializeProcess()
    {
        if (text != null) return true;

        moduleBase = GameController.Memory.AddressOfProcess;
        if (processHandle == IntPtr.Zero)
            processHandle = OpenProcess(0x1F0FFF, false, GameController.Memory.Process.Id);

        // Locate the .text section through the PE headers.
        var header = Read(moduleBase, 0x1000);
        if (header == null) return false;
        var nt = BitConverter.ToInt32(header, 0x3C);
        var sections = BitConverter.ToUInt16(header, nt + 6);
        var table = nt + 24 + BitConverter.ToUInt16(header, nt + 20);

        for (var i = 0; i < sections; i++)
        {
            var s = table + i * 40;
            if (System.Text.Encoding.ASCII.GetString(header, s, 8).TrimEnd('\0') != ".text") continue;
            textBase = moduleBase + BitConverter.ToUInt32(header, s + 12);
            text = Read(textBase, BitConverter.ToInt32(header, s + 8));
            break;
        }

        return text != null;
    }

    // Finds a signature that matches exactly once and has not changed since it was read.
    private long Find(string name, string pattern)
    {
        if (!InitializeProcess())
        {
            DebugWindow.LogError("WheresMyZoomAt: cannot read game memory. Run the HUD as admin.");
            return 0;
        }

        var count = SigScan.Find(text, pattern, out var offset);
        if (count != 1)
        {
            DebugWindow.LogError($"WheresMyZoomAt: {name}: {(count == 0 ? "signature not found (game updated, or already patched - restart the game)" : "signature is ambiguous")}");
            return 0;
        }

        var length = pattern.Split(' ').Length;
        var live = Read(textBase + offset, length);
        if (live == null || !live.SequenceEqual(text.Skip(offset).Take(length)))
        {
            DebugWindow.LogError($"WheresMyZoomAt: {name}: code already modified, restart the game.");
            return 0;
        }

        return textBase + offset;
    }

    // Checks the float(s) referenced by a RIP-relative operand, to be sure we hooked the right code.
    private bool NativeValue(long displacementAddress, params float[] expected)
    {
        var disp = Read(displacementAddress, 4);
        if (disp == null) return false;
        var data = Read(displacementAddress + 4 + BitConverter.ToInt32(disp), expected.Length * 4);
        return data != null && expected.Select((v, i) => Math.Abs(BitConverter.ToSingle(data, i * 4) - v) < 0.0001f).All(x => x);
    }

    // One page within rel32 range of the module, handed out in 64-byte slots.
    private long Cave()
    {
        for (var a = (moduleBase & ~0xFFFFL) - 0x10000; cavePage == 0 && a > moduleBase - 0x70000000L && a > 0; a -= 0x10000)
            cavePage = VirtualAllocEx(processHandle, (IntPtr)a, 0x1000, MEM_COMMIT_RESERVE, PAGE_EXECUTE_READWRITE);

        if (cavePage == 0 || caveUsed + 64 > 0x1000) return 0;
        caveUsed += 64;
        return cavePage + caveUsed - 64;
    }

    private static byte[] Rel32(long nextInstruction, long target) => BitConverter.GetBytes(checked((int)(target - nextInstruction)));

    private static byte[] Bytes(params object[] parts) =>
        parts.SelectMany(p => p is byte[] a ? a : new[] { Convert.ToByte(p) }).ToArray();

    // Replaces `length` bytes at `address` with a jump to a cave holding `data` (at +0) and code (at +16).
    // `body(codeAddress, dataAddress)` returns the code; a jump back to address + length is appended.
    private void Hook(string name, long address, int length, byte[] data, Func<long, long, byte[]> body)
    {
        // Reuse the same slot when a patch is re-enabled.
        if (!caves.TryGetValue(name, out var cave) && (cave = Cave()) != 0) caves[name] = cave;
        if (cave == 0)
        {
            DebugWindow.LogError($"WheresMyZoomAt: {name}: could not allocate memory near the game.");
            return;
        }

        var code = cave + 16;
        var instructions = body(code, cave);
        var jumpBack = code + instructions.Length;
        if (!Write(cave, data) || !Write(code, Bytes(instructions, 0xE9, Rel32(jumpBack + 5, address + length))))
        {
            DebugWindow.LogError($"WheresMyZoomAt: {name}: failed to write code cave.");
            return;
        }

        var patch = Enumerable.Repeat((byte)0x90, length).ToArray();
        Bytes(0xE9, Rel32(address + 5, code)).CopyTo(patch, 0);
        Patch(name, address, patch);
    }

    // Writes the patch and remembers the original bytes so it can be undone.
    private void Patch(string name, long address, byte[] patch)
    {
        var original = Read(address, patch.Length);
        if (original != null && WriteCode(address, patch))
        {
            applied[name] = (address, original, patch);
            DebugWindow.LogMsg($"WheresMyZoomAt: {name} enabled.");
        }
        else DebugWindow.LogError($"WheresMyZoomAt: {name}: write failed. Error: {Marshal.GetLastWin32Error()}");
    }

    private void Disable(string name)
    {
        if (!applied.TryGetValue(name, out var p)) return;

        var live = Read(p.Address, p.Patched.Length);
        if (live == null || !live.SequenceEqual(p.Patched) || !WriteCode(p.Address, p.Original))
        {
            DebugWindow.LogError($"WheresMyZoomAt: {name}: could not restore, restart the game.");
            return;
        }

        applied.Remove(name);
        DebugWindow.LogMsg($"WheresMyZoomAt: {name} disabled.");
    }

    private void ApplyZoomPatch()
    {
        const string name = "Zoom";
        if (applied.ContainsKey(name)) return;
        // minss xmm1,[1.0] ; movss [rsi+zoom],xmm1 ; mov byte ptr [r14],1
        var a = Find(name, "F3 0F 5D 0D ? ? ? ? F3 0F 11 8E ? ? 00 00 41 C6 06 01");
        if (a == 0 || !NativeValue(a + 4, 1.0f)) return;

        Hook(name, a, 8, BitConverter.GetBytes(30.0f),
            (code, data) => Bytes(0xF3, 0x0F, 0x5D, 0x0D, Rel32(code + 8, data)));
    }

    private void ApplyIncrementalZoomPatch()
    {
        const string name = "Zoom step";
        if (applied.ContainsKey(name)) return;
        // mulss xmm1,[0.2] ; addss xmm1,[rsi+zoom] ; maxss xmm1,xmm0
        var a = Find(name, "F3 0F 59 0D ? ? ? ? F3 0F 58 8E ? ? 00 00 F3 0F 5F C8");
        if (a == 0 || !NativeValue(a + 4, 0.2f)) return;

        Hook(name, a, 8, BitConverter.GetBytes(0.5f),
            (code, data) => Bytes(0xF3, 0x0F, 0x59, 0x0D, Rel32(code + 8, data)));
    }

    private void ApplyFastZoomPatch()
    {
        const string name = "Instant zoom";
        if (applied.ContainsKey(name)) return;
        // movss [rbx+zoom],xmm1 -> movss [rbx+zoom],xmm6 (store the target value directly)
        var a = Find(name, "F3 0F 11 8B ? ? 00 00 EB ? F3 0F 10 25 ? ? ? ? 0F 28 DE");
        if (a == 0) return;

        var before = Read(a - 41, 41);
        var here = Read(a + 4, 4);
        if (before == null || here == null
            || !before.Skip(37).SequenceEqual(new byte[] { 0xF3, 0x0F, 0x58, 0xCA }) // addss xmm1,xmm2
            || !before.Skip(4).Take(4).SequenceEqual(here))                         // same zoom field
        {
            DebugWindow.LogError($"WheresMyZoomAt: {name}: surrounding code changed.");
            return;
        }

        Patch(name, a + 3, new byte[] { 0xB3 });
    }

    private void ApplyBrightnessPatch()
    {
        const string name = "Light radius";
        if (applied.ContainsKey(name)) return;
        // mulss xmm15,[800.0] ; addss xmm10,xmm7
        var a = Find(name, "F3 44 0F 59 3D ? ? ? ? F3 44 0F 58 D7 48 8D 44 24 ? 48 8B CB");
        if (a == 0 || !NativeValue(a + 5, 800.0f)) return;

        writtenRadius = Settings.QOLMenu.LightRadius.Value;
        Hook(name, a, 9, BitConverter.GetBytes(writtenRadius),
            (code, data) => Bytes(0xF3, 0x44, 0x0F, 0x59, 0x3D, Rel32(code + 9, data)));
    }

    private void ApplyBrightnessHeight()
    {
        const string name = "Light height";
        if (applied.ContainsKey(name)) return;
        // movdqa xmm0,[light vector]
        var a = Find(name, "66 0F 6F 05 ? ? ? ? 4C 8D 44 24 ? 48 8D 54 24 ? 48 8D 4C 24 ? 0F 11 44 24 ?");
        if (a == 0 || !NativeValue(a + 4, -22.5f, -83.5f, -100.0f, 0.0f)) return;

        var vector = new[] { -22.5f, -83.5f, -1000.0f, 0.0f }.SelectMany(BitConverter.GetBytes).ToArray();
        Hook(name, a, 8, vector,
            (code, data) => Bytes(0x0F, 0x10, 0x05, Rel32(code + 7, data))); // movups xmm0,[data]
    }

    private void ApplyMaphack()
    {
        const string name = "Maphack";
        if (applied.ContainsKey(name)) return;
        // Invert the visibility_fully_revealed branch: je -> jne
        var a = Find(name, "74 ? 0F 28 C7 EB ? 41 0F 28 C0 F3 0F 11 85 ? ? ? ? 45 33 C0 BA 19 00 00 00 48 8D 0D ? ? ? ?");
        if (a == 0) return;

        var code = Read(a, 34);
        var flag = code == null ? null : Read(a + 34 + BitConverter.ToInt32(code, 30), 26);
        if (flag == null || code[1] != 5 || code[6] != 4
            || System.Text.Encoding.ASCII.GetString(flag) != "visibility_fully_revealed\0")
        {
            DebugWindow.LogError($"WheresMyZoomAt: {name}: surrounding code changed.");
            return;
        }

        Patch(name, a, new byte[] { 0x75 });
    }

    // Applies slider changes while light radius is enabled.
    public override void Tick()
    {
        var radius = Settings.QOLMenu.LightRadius.Value;
        if (radius != writtenRadius && applied.ContainsKey("Light radius")
            && Write(caves["Light radius"], BitConverter.GetBytes(radius)))
            writtenRadius = radius;
    }

    public override void OnLoad()
    {
        _isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

        Action fastZoom = () => { ApplyIncrementalZoomPatch(); ApplyFastZoomPatch(); };
        Action brightness = () => { ApplyBrightnessPatch(); ApplyBrightnessHeight(); };

        Settings.ZoomMenu.EnableZoom.OnPressed = ApplyZoomPatch;
        Settings.ZoomMenu.DisableZoom.OnPressed = () => Disable("Zoom");
        Settings.ZoomMenu.EnableFastZoom.OnPressed = fastZoom;
        Settings.ZoomMenu.DisableFastZoom.OnPressed = () => { Disable("Zoom step"); Disable("Instant zoom"); };
        Settings.QOLMenu.EnableBrightness.OnPressed = brightness;
        Settings.QOLMenu.DisableBrightness.OnPressed = () => { Disable("Light radius"); Disable("Light height"); };
        Settings.MaphackMenu.EnableMaphack.OnPressed = ApplyMaphack;
        Settings.MaphackMenu.DisableMaphack.OnPressed = () => Disable("Maphack");

        InitializeProcess();

        if (Settings.ZoomMenu.EnableZoomAtLaunch) ApplyZoomPatch();
        if (Settings.ZoomMenu.EnableFastZoomAtLaunch) fastZoom();
        if (Settings.QOLMenu.EnableBrightnessAtLaunch) brightness();
        if (Settings.MaphackMenu.EnableMaphackAtLaunch) ApplyMaphack();
    }

    public override void Render()
    {
        if (!_isAdmin)
        {
            ImGui.Begin("Warning");

            string msg = "You need to run the ExileCore2 as admin for WheresMyZoomAt to function.";

            var windowRect = GameController.Window.GetWindowRectangleReal();
            ImGui.SetWindowPos(new Vector2(windowRect.Width / 2 - ImGui.CalcTextSize(msg).X / 2, windowRect.Height / 2 - ImGui.CalcTextSize(msg).Y / 2));
            ImGui.SetWindowSize(new Vector2(ImGui.CalcTextSize(msg).X + 30, ImGui.CalcTextSize(msg).Y + 70));
            ImGui.SetCursorPos(new Vector2(ImGui.GetWindowSize().X / 2 - ImGui.CalcTextSize(msg).X / 2, ImGui.GetWindowSize().Y / 2 - ImGui.CalcTextSize(msg).Y / 2));

            ImGui.Text(msg);

            ImGui.SetCursorPos(new Vector2(ImGui.GetWindowSize().X / 2 - 50, ImGui.GetWindowSize().Y - 30));
            if (ImGui.Button("Ignore"))
            {
                _isAdmin = true;
            }

            ImGui.End();
        }
    }
}
