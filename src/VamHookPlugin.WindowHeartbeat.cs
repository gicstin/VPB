using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using VPB.src.util;

namespace VPB
{
    public partial class VamHookPlugin
    {
        private bool m_WindowHeartbeatDisabled = Environment.OSVersion.Platform != PlatformID.Win32NT;
        private bool m_WindowHeartbeatLogged;
        private bool m_WindowHeartbeatWarned;
        private float m_NextWindowHeartbeat;
        private IntPtr m_WindowHeartbeatWindow;

        private void UpdateWindowHeartbeat()
        {
            if (m_WindowHeartbeatDisabled) return;
            float now = Time.realtimeSinceStartup;
            if (now < m_NextWindowHeartbeat) return;
            m_NextWindowHeartbeat = now + 1f;
            try
            {
                PostWindowHeartbeat(now);
            }
            catch (Exception ex)
            {
                m_WindowHeartbeatDisabled = true;
                VPBLogger.Perf.LogWarning("[WindowHeartbeat] Disabled: native window API unavailable or failed. " + ex);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void PostWindowHeartbeat(float now)
        {
            uint threadId = WindowHeartbeatNative.GetCurrentThreadId();
            uint processId;
            if (m_WindowHeartbeatWindow != IntPtr.Zero
                && WindowHeartbeatNative.GetWindowThreadProcessId(m_WindowHeartbeatWindow, out processId) != threadId)
                m_WindowHeartbeatWindow = IntPtr.Zero;

            if (m_WindowHeartbeatWindow == IntPtr.Zero)
            {
                var className = new StringBuilder(64);
                WindowHeartbeatNative.EnumThreadWindows(threadId, delegate(IntPtr window, IntPtr parameter)
                {
                    className.Length = 0;
                    WindowHeartbeatNative.GetClassNameW(window, className, className.Capacity);
                    if (!string.Equals(className.ToString(), "UnityWndClass", StringComparison.Ordinal)) return true;
                    m_WindowHeartbeatWindow = window;
                    return false;
                }, IntPtr.Zero);
                if (m_WindowHeartbeatWindow == IntPtr.Zero)
                {
                    if (now >= 30f) WarnWindowHeartbeat("Waiting for the Unity player window; heartbeat not active.");
                    return;
                }
            }

            if (!WindowHeartbeatNative.PostMessageW(m_WindowHeartbeatWindow, 0, IntPtr.Zero, IntPtr.Zero))
            {
                int error = Marshal.GetLastWin32Error();
                m_WindowHeartbeatWindow = IntPtr.Zero;
                if (!m_WindowHeartbeatWarned)
                    WarnWindowHeartbeat("Could not post heartbeat (Win32 error " + error + "); retrying window lookup.");
                return;
            }
            if (!m_WindowHeartbeatLogged)
            {
                m_WindowHeartbeatLogged = true;
                VPBLogger.Perf.LogMessage("[WindowHeartbeat] Enabled (1s) to prevent false idle-window unresponsive detection.");
            }
        }

        private void WarnWindowHeartbeat(string message)
        {
            if (m_WindowHeartbeatWarned) return;
            m_WindowHeartbeatWarned = true;
            VPBLogger.Perf.LogWarning("[WindowHeartbeat] " + message);
        }

        private static class WindowHeartbeatNative
        {
            internal delegate bool EnumWindowProc(IntPtr window, IntPtr parameter);

            [DllImport("kernel32.dll", ExactSpelling = true)]
            internal static extern uint GetCurrentThreadId();

            [DllImport("user32.dll", ExactSpelling = true)]
            internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

            [DllImport("user32.dll", ExactSpelling = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool EnumThreadWindows(uint threadId, EnumWindowProc callback, IntPtr parameter);

            [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
            internal static extern int GetClassNameW(IntPtr window, StringBuilder className, int capacity);

            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        }
    }
}
