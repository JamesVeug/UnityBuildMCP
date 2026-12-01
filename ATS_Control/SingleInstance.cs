using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace UnityMcp.Control;

/// <summary>
/// TEST AID for two copies of the game at once (the multiplayer mod's tests). The game is built with Unity's "Force Single
/// Instance": the player holds a named mutex ("...-SingleInstanceMutex-...") and a second copy that finds it shows
/// "Another instance is already running" and stops. Closing that mutex's handle in this process lets one more copy start
/// (which then holds a mutex of its own). Nothing else of the game depends on the handle.
/// </summary>
internal static class SingleInstance
{
    private const int ObjectNameInformation = 1;
    private const int ObjectTypeInformation = 2;

    [DllImport("ntdll.dll")]
    private static extern int NtQueryObject(IntPtr handle, int infoClass, IntPtr buffer, int length, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetHandleInformation(IntPtr handle, out uint flags);

    /// <summary>POST /game/single_instance/release: closes this process's single-instance mutex. Says which it closed.</summary>
    public static object Release()
    {
        List<string> closed = new List<string>();
        List<string> failed = new List<string>();
        int mutexes = 0;
        IntPtr buffer = Marshal.AllocHGlobal(4096);
        try
        {
            // Handle values are multiples of 4; a process of this size has a few thousand
            for (int value = 4; value < 0x40000; value += 4)
            {
                IntPtr handle = new IntPtr(value);
                if (!GetHandleInformation(handle, out _))
                {
                    continue;
                }

                // The type first: asking some kinds of handle (a pipe waiting for data) for their name can hang
                if (Query(handle, ObjectTypeInformation, buffer) != "Mutant")
                {
                    continue;
                }

                mutexes++;
                string name = Query(handle, ObjectNameInformation, buffer);
                if (name == null || name.IndexOf("SingleInstanceMutex", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                if (CloseHandle(handle))
                {
                    closed.Add(name);
                }
                else
                {
                    failed.Add($"{name}: error {Marshal.GetLastWin32Error()}");
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        if (closed.Count > 0)
        {
            ControlPlugin.Log.LogWarning($"TEST AID: closed the single-instance mutex ({string.Join(", ", closed)}): another copy of the game can start now.");
        }

        return new { released = closed.Count > 0, closed, failed, mutexesSeen = mutexes };
    }

    /// <summary>The UNICODE_STRING both information classes start with (length in bytes, then the pointer at offset 8 on x64).</summary>
    private static string Query(IntPtr handle, int infoClass, IntPtr buffer)
    {
        if (NtQueryObject(handle, infoClass, buffer, 4096, out _) != 0)
        {
            return null;
        }

        int length = (ushort)Marshal.ReadInt16(buffer);
        IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
        return length == 0 || text == IntPtr.Zero ? null : Marshal.PtrToStringUni(text, length / 2);
    }
}
