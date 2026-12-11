using System.Runtime.InteropServices;

namespace BtJoin;

internal static class NativeMethods
{
    /// <summary>Removes (unpairs) a device by Bluetooth address. Returns 0 on success, otherwise a Windows error code.</summary>
    [DllImport("bthprops.cpl", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint BluetoothRemoveDevice(ref ulong address);
}
