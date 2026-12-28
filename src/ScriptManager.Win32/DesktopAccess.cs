using System.Runtime.InteropServices;

namespace ScriptManager.Win32;

public enum DesktopAccessState
{
    Usable,

    /// <summary>Remote Desktop was closed: the session lives on, but nothing in it is drawn or takes clicks.</summary>
    Disconnected,

    /// <summary>Locked, or Windows is asking for permission.</summary>
    Locked
}

/// <summary>Whether programs on the main desktop can click and see each other right now.</summary>
public static class DesktopAccess
{
    private const int CurrentSession = -1;
    private const int ConnectState = 8;
    private const int Disconnected = 4;

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(nint server, int sessionId, int infoClass, out nint buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint memory);

    public static DesktopAccessState Check()
    {
        if (WTSQuerySessionInformationW(0, CurrentSession, ConnectState, out var buffer, out var bytes))
        {
            try
            {
                if (bytes >= sizeof(int) && Marshal.ReadInt32(buffer) == Disconnected) return DesktopAccessState.Disconnected;
            }
            finally
            {
                WTSFreeMemory(buffer);
            }
        }
        return InteractiveDesktop.IsDefaultInput() ? DesktopAccessState.Usable : DesktopAccessState.Locked;
    }
}
