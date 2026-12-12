# BtJoin

**Pair and unpair Bluetooth devices from the Windows command line.**

`btjoin.exe` is a small, standalone console tool for Windows 10/11 that pairs and unpairs a Bluetooth device by address or name, with no Settings app and no clicking.

## Features

- Pair or unpair a device with a single command
- Select a device by Bluetooth address (`-b`) or exact device name (`-n`)
- Accepts `-b VALUE`, `-bVALUE` and `-b=VALUE` (same for `-n`)
- Fast pairing by address: connects straight to the address with no Bluetooth scan (about 2 s in testing)
- Fallback scan: if the direct lookup fails, scans for the device and runs a discovery watcher for up to 15 seconds
- Uses the Windows pairing flow (`ConfirmOnly`, no PIN) and answers the confirmation request automatically
- Direct, address-based unpairing that works even when Windows doesn't list the device
- Refuses to act without an explicit target, so it never touches "all devices"
- Single self-contained `.exe`: no .NET install needed to run it

## Quick start

Put `btjoin.exe` in a folder, open PowerShell there, and run:

```powershell
# Pair
.\btjoin.exe -p -b "AA:BB:CC:DD:EE:FF"

# Unpair
.\btjoin.exe -u -b "AA:BB:CC:DD:EE:FF"
```

`AA:BB:CC:DD:EE:FF` is a placeholder. Replace it with your device's Bluetooth address (see [Finding the address](#finding-the-address)).

## Requirements

**To run:** Windows 10 or 11, x64, with a Bluetooth adapter.

**To build:** Windows x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

## Download

Grab `btjoin.exe` from the [Releases](https://github.com/SanguShellz/btjoin/releases) page. It is self-contained (about 97 MB, because it bundles the .NET runtime), so you can put it anywhere.

## Build from source

```powershell
git clone https://github.com/SanguShellz/btjoin.git
cd btjoin
.\build.ps1          # or double-click build.bat
```

The result is `publish\btjoin.exe`.

> **Run `publish\btjoin.exe`, not an exe from `bin\` or `obj\`.** A plain `dotnet build` or Visual Studio build produces a small launcher that needs `btjoin.dll` and other runtime files next to it. Copied on its own, it fails with *"The application to execute does not exist: btjoin.dll"*. `build.ps1` publishes a single self-contained file that runs anywhere.

## Usage

```powershell
btjoin {-p | -u} {-b <address> | -n <name>}
```

| Option | Meaning |
|--------|---------|
| `-p` | Pair a discoverable device |
| `-u` | Unpair a device |
| `-b` | Bluetooth address, e.g. `AA:BB:CC:DD:EE:FF` (separators optional) |
| `-n` | Exact Windows device name, e.g. `"Wireless Headphones"`. Pairing by name is slow; see [Limitations](#limitations) |
| `-h`, `--help` | Show help |

Exactly one of `-p` / `-u` and one of `-b` / `-n` is required.

### Examples

```powershell
# Pair by address
.\btjoin.exe -p -b "AA:BB:CC:DD:EE:FF"

# Unpair by address
.\btjoin.exe -u -b "AA:BB:CC:DD:EE:FF"

# Pair by exact device name
.\btjoin.exe -p -n "Wireless Headphones"

# Unpair by exact device name
.\btjoin.exe -u -n "Wireless Headphones"

# Show help
.\btjoin.exe -h
.\btjoin.exe --help
```

**Equivalent ways to write the same option.** Quotes are optional when the value has no spaces:

```powershell
.\btjoin.exe -p -b "AA:BB:CC:DD:EE:FF"   # separate value
.\btjoin.exe -p -bAA:BB:CC:DD:EE:FF      # attached
.\btjoin.exe -p -b=AA:BB:CC:DD:EE:FF     # attached with =
```

**Address formats.** Everything except hex digits is ignored and case doesn't matter, so these all mean the same device:

```powershell
.\btjoin.exe -p -b "AA:BB:CC:DD:EE:FF"
.\btjoin.exe -p -b "AA-BB-CC-DD-EE-FF"
.\btjoin.exe -p -b AABBCCDDEEFF
```

**Run from anywhere.** Use the full path, or add the folder to your `PATH` and drop the `.\`:

```powershell
& "C:\Tools\btjoin.exe" -p -b "AA:BB:CC:DD:EE:FF"
btjoin -u -b "AA:BB:CC:DD:EE:FF"
```

**Use in scripts.** The exit code is `0` on success and `1` on failure:

```powershell
.\btjoin.exe -u -b "AA:BB:CC:DD:EE:FF"
if ($LASTEXITCODE -eq 0) { "Unpaired" } else { "Failed" }

# Re-pair: remove, then pair again
.\btjoin.exe -u -b "AA:BB:CC:DD:EE:FF"
.\btjoin.exe -p -b "AA:BB:CC:DD:EE:FF"
```

**Command Prompt (cmd.exe):**

```bat
btjoin.exe -p -b "AA:BB:CC:DD:EE:FF"
```

> Prefer `-b` for pairing and unpairing. In testing, pairing by address took about 2 seconds and pairing by name about 30. See [Limitations](#limitations).
>
> Address-based unpair calls Windows directly and works even when Windows doesn't list the device. Unpairing by name relies on Windows listing the device first.

### Finding the address

- **Device Manager:** open the Bluetooth device → Properties → Details → *Device instance path*. The 12 hex digits after `DEV_` are the address.
- **PowerShell:**

  ```powershell
  Get-PnpDevice -Class Bluetooth |
    Select-Object FriendlyName, InstanceId
  ```

  Look for `DEV_` followed by 12 hex digits in the `InstanceId` (for example `DEV_AABBCCDDEEFF`). The device must already be known to Windows for it to be listed; if it isn't, use a Bluetooth scanner such as Bluetooth Viewer.
- **Bluetooth Viewer:** [Bluetooth Viewer by NirSoft](https://www.nirsoft.net/utils/bluetooth_viewer.html) can scan for Bluetooth devices and display their information, including device addresses.

### Preparing a device for pairing

Put the device into its Bluetooth pairing or discovery mode according to its manufacturer's instructions, then run the pair command. The device must be discoverable and not already paired. If it is already paired, unpair it first.

> An elevated (administrator) terminal may be needed depending on your Windows setup.

### Exit codes

`0` on success, `1` on any error (the message is printed to stderr).

## How it works

**Pairing** uses the Windows Runtime pairing API, the same mechanism behind Windows Settings:

1. With `-b`, looks the device up directly by its Bluetooth address (`BluetoothDevice.FromBluetoothAddressAsync`, 8 second limit). This needs no scan.
2. If the direct lookup fails or times out, or when `-n` is used, scans the unpaired Bluetooth device list for a match on normalized address (or exact name). Windows runs a full inquiry for this scan, which takes about 30 seconds.
3. If the scan finds nothing, runs a `DeviceWatcher` for up to 15 seconds so a device that starts advertising a moment later is still found.
4. Calls `DeviceInformationCustomPairing.PairAsync` with `ConfirmOnly` and protection level `None`, and accepts the confirmation request.

`CanPair = false` is treated as advisory. Some devices report it even while they are discoverable and can be paired from Settings, so BtJoin still attempts the pairing.

**Unpairing** by address calls `BluetoothRemoveDevice()` directly with the address you supply. Devices paired through the custom WinRT flow are not always returned by WinRT paired-device enumeration, so the direct call is used first and is the more reliable path.

## Limitations

- **Pairing by name (`-n`) is slow, about 30 seconds in testing.** Windows only lists unpaired devices after a full Bluetooth inquiry scan, and BtJoin has to wait for it to finish before it can match a name. Pairing by address (`-b`) skips the scan and took about 2 seconds. Use `-b` whenever you know the address.
- **The direct address lookup needs the device to be reachable.** It must be in pairing mode and in range when you run the command. If the lookup fails or doesn't answer within 8 seconds, BtJoin falls back to the scan, which takes about 30 seconds.
- **Name matching is exact** (case-insensitive), and the device must already appear under that name in Windows' device list.
- Pairing uses the confirmation-only (`ConfirmOnly`) flow and cannot supply a PIN. Devices that need a PIN or passkey are not supported.

## Troubleshooting

| Symptom | What to try |
|---------|-------------|
| `The application to execute does not exist: 'btjoin.dll'` | You're running a non-published exe. Use `publish\btjoin.exe` from `build.ps1`. |
| `No unpaired, discoverable Bluetooth device matched ...` | Put the device in pairing mode, keep it close, and make sure it isn't already paired. |
| `CanPair=False` is printed | Normal for some devices. BtJoin continues anyway. |
| Pairing takes about 30 seconds | You are pairing by name (`-n`), or the direct lookup fell back to the scan. Use `-b` with the device's address and check the output for a `Direct lookup` line. |
| `A PIN argument is not supported` | Use `-p` on its own, with no value attached. |
| Unpair reports a Windows error code | Check the address, and try an elevated terminal. |

## Project layout

```
BtJoin/
├─ build.ps1 / build.bat      Build scripts (publish a single-file exe)
├─ BtJoin.sln
├─ LICENSE                    MIT license
├─ docs/                      About text and release notes
└─ src/BtJoin/
   ├─ Program.cs              Entry point
   ├─ WinRtPairing.cs         Pair / unpair logic and argument parsing
   ├─ NativeMethods.cs        BluetoothRemoveDevice P/Invoke
   ├─ Bluetooth.ico           Executable icon
   └─ BtJoin.csproj
```

## Tested with

- Windows 11, with a Nintendo Joy-Con (R) paired by address. Compatibility depends on the device's support for the Windows confirmation-based pairing flow. Reports and testing feedback are welcome.

## AI Disclosure

This project was created with the assistance of AI.

## License

[MIT](LICENSE)
