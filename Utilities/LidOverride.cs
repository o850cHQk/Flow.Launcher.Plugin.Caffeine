using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace Flow.Launcher.Plugin.Caffeine.Utilities;

/// <summary>
/// Temporarily sets the active power plan's lid-close action to "Do nothing" (AC and battery)
/// so the computer stays awake with the lid closed. Restores the original action on stop,
/// including after a crash (state is persisted to disk).
/// </summary>
internal static class LidOverride
{
    private static readonly Guid SystemButtonSubGroup = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    private static readonly Guid LidCloseAction = new("5ca83367-6e45-459f-a27b-476b1d01c936");

    private static readonly string StateFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Flow.Launcher.Plugin.Caffeine",
        "lid-override-state.txt");

    private const uint ErrorSuccess = 0;
    private const uint LidActionDoNothing = 0;

    private static readonly object _lock = new();

    private static bool _active;
    private static Guid _scheme;
    private static uint _originalAc;
    private static uint _originalDc;

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    /// <summary>
    /// Set lid-close action to "Do nothing" for AC and battery. Idempotent.
    /// </summary>
    internal static bool Apply()
    {
        lock (_lock)
        {
            if (_active)
                return true;
            if (File.Exists(StateFilePath) && !RestoreLocked())
                return false;

            var scheme = NativeGetActiveScheme();
            if (scheme is not Guid s || s == Guid.Empty)
                return false;
            var original = NativeReadLidActions(s);
            if (original is not { } actions)
                return false;

            if (!TrySaveState(s, actions.Ac, actions.Dc))
                return false;

            if (!NativeWriteLidActions(s, LidActionDoNothing, LidActionDoNothing) || !NativeActivateScheme(s))
            {
                NativeWriteLidActions(s, actions.Ac, actions.Dc);
                NativeActivateScheme(s);
                TryDeleteStateFile();
                return false;
            }

            _scheme = s;
            _originalAc = actions.Ac;
            _originalDc = actions.Dc;
            _active = true;
            return true;
        }
    }

    /// <summary>
    /// Restore the original lid-close actions. Also recovers an override left behind by a
    /// previous crash, in which case the state file is loaded when no override is in memory.
    /// </summary>
    internal static bool Restore()
    {
        lock (_lock)
        {
            return RestoreLocked();
        }
    }

    private static bool RestoreLocked()
    {
        if (!_active)
        {
            if (!File.Exists(StateFilePath))
                return true;
            if (!TryLoadState(out _scheme, out _originalAc, out _originalDc))
            {
                TryDeleteStateFile();
                return true;
            }
        }

        var active = NativeGetActiveScheme();
        if (active is not Guid activeScheme || activeScheme == Guid.Empty)
            return false;

        if (!NativeWriteLidActions(_scheme, _originalAc, _originalDc))
            return false;
        if (_scheme == activeScheme && !NativeActivateScheme(activeScheme))
            return false;

        _active = false;
        TryDeleteStateFile();
        return true;
    }

    private static Guid? NativeGetActiveScheme()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var pointer) != ErrorSuccess || pointer == IntPtr.Zero)
            return null;
        try
        {
            var scheme = Marshal.PtrToStructure<Guid>(pointer);
            return scheme == Guid.Empty ? null : scheme;
        }
        finally
        {
            LocalFree(pointer);
        }
    }

    private static (uint Ac, uint Dc)? NativeReadLidActions(Guid scheme)
    {
        var subGroup = SystemButtonSubGroup;
        var setting = LidCloseAction;
        var acResult = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, out var ac);
        var dcResult = PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, out var dc);
        if (acResult != ErrorSuccess || dcResult != ErrorSuccess || ac > 3 || dc > 3)
            return null;
        return (ac, dc);
    }

    private static bool NativeWriteLidActions(Guid scheme, uint ac, uint dc)
    {
        var subGroup = SystemButtonSubGroup;
        var setting = LidCloseAction;
        if (PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, ac) != ErrorSuccess)
            return false;
        return PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, dc) == ErrorSuccess;
    }

    private static bool NativeActivateScheme(Guid scheme)
    {
        return PowerSetActiveScheme(IntPtr.Zero, ref scheme) == ErrorSuccess;
    }

    private static bool TrySaveState(Guid scheme, uint ac, uint dc)
    {
        try
        {
            var dir = Path.GetDirectoryName(StateFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var tempPath = StateFilePath + ".tmp";
            File.WriteAllLines(tempPath, new[]
            {
                scheme.ToString("D"),
                ac.ToString(CultureInfo.InvariantCulture),
                dc.ToString(CultureInfo.InvariantCulture)
            });
            File.Move(tempPath, StateFilePath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryLoadState(out Guid scheme, out uint ac, out uint dc)
    {
        scheme = Guid.Empty;
        ac = 0;
        dc = 0;
        try
        {
            var lines = File.ReadAllLines(StateFilePath);
            if (lines.Length < 3)
                return false;
            if (!Guid.TryParse(lines[0], out scheme) || scheme == Guid.Empty)
                return false;
            if (!uint.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out ac) || ac > 3)
                return false;
            if (!uint.TryParse(lines[2], NumberStyles.None, CultureInfo.InvariantCulture, out dc) || dc > 3)
                return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteStateFile()
    {
        try
        {
            File.Delete(StateFilePath);
        }
        catch
        {
        }
    }
}
