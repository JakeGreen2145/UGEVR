#if UGEVR_UNITY55
using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    // Older players have OnApplicationFocus but no Application.isFocused.
    // Require both Unity confirmation and the foreground player window. Even a
    // dialog belonging to this process must not receive gameplay input.
    internal static class PlayerWindowFocus
    {
        internal interface IWindows
        {
            IntPtr Foreground();
            uint ProcessId { get; }
            uint Owner(IntPtr window);
            bool IsPlayer(IntPtr window);
        }

        struct Windows : IWindows
        {
            [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
            [DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();
            [DllImport("user32.dll", ExactSpelling = true)]
            static extern unsafe int GetClassNameW(IntPtr window, char* name, int capacity);

            public IntPtr Foreground() => GetForegroundWindow();
            public uint ProcessId => GetCurrentProcessId();
            public uint Owner(IntPtr window) =>
                GetWindowThreadProcessId(window, out uint process) == 0 ? 0 : process;

            public unsafe bool IsPlayer(IntPtr window)
            {
                const string expected = "UnityWndClass";
                char* name = stackalloc char[32];
                if (GetClassNameW(window, name, 32) != expected.Length) return false;
                for (int i = 0; i < expected.Length; i++)
                    if (name[i] != expected[i]) return false;
                return true;
            }
        }

        static volatile bool confirmed;
        internal static void Report(bool focused) { confirmed = focused; }
        internal static bool Current => Read(new Windows());

        internal static bool Read<T>(T windows) where T : struct, IWindows
        {
            if (!confirmed) return false;
            try
            {
                var window = windows.Foreground();
                if (window == IntPtr.Zero) return false;
                uint owner = windows.Owner(window);
                return owner != 0 && owner == windows.ProcessId && windows.IsPlayer(window) &&
                    windows.Foreground() == window && confirmed;
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
            catch (BadImageFormatException) { return false; }
        }
    }
}
#endif
