using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Foundation;

namespace BtJoin;

/// <summary>
/// Windows Runtime pairing implementation for btjoin.
/// Uses the same Windows device-pairing workflow exposed by Windows Settings.
/// </summary>
internal static class WinRtPairing
{
    private const string AddressProperty = "System.Devices.Aep.DeviceAddress";

    public static async Task RunAsync(string[] args)
    {
        if (args.Any(a => a.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
                          a.Equals("--help", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine("btjoin - pair and unpair Bluetooth devices\n" +
                              "Usage: btjoin {-p | -u} {-bBluetoothAddress | -nDeviceName}\n" +
                              "  -p  Pair a discovered device (Windows may show a confirmation prompt).\n" +
                              "  -u  Unpair a remembered device.\n" +
                              "  -b  Bluetooth address, e.g. AA:BB:CC:DD:EE:FF\n" +
                              "  -n  Exact Windows device name, e.g. \"Wireless Headphones\"");
            return;
        }

        bool unpair = HasSwitch(args, "-u");
        bool pair = HasSwitch(args, "-p");
        if (unpair == pair)
            throw new ArgumentException("Specify exactly one operation: -p (pair) or -u (unpair).");

        string? address = GetValue(args, "-b");
        string? name = GetValue(args, "-n");
        if (string.IsNullOrWhiteSpace(address) && string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Specify a device using -bBluetoothAddress or -nDeviceName. Refusing to affect all devices.");

        // This Windows pairing flow does not accept a PIN; reject a supplied PIN
        // rather than silently pretending it was used.
        var pairArg = args.FirstOrDefault(a => a.StartsWith("-p", StringComparison.OrdinalIgnoreCase));
        if (pair && pairArg is { Length: > 2 })
            throw new ArgumentException("A PIN argument is not supported by the Windows pairing flow. Use -p without a PIN.");

        // Address-based unpairing is deliberately direct. WinRT paired-device
        // enumeration can omit devices paired through the custom WinRT flow.
        // Keep the known-working legacy removal call, but do not use legacy
        // enumeration or legacy pairing-state flags.
        if (unpair && !string.IsNullOrWhiteSpace(address))
        {
            Console.WriteLine($"Unpairing Bluetooth address {address} directly...");
            string normalizedAddress = NormalizeAddress(address);
            if (normalizedAddress.Length != 12 ||
                !ulong.TryParse(normalizedAddress,
                    System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out ulong bluetoothAddress))
                throw new ArgumentException($"Invalid Bluetooth address '{address}'. Expected 12 hexadecimal digits.");

            uint removeResult = NativeMethods.BluetoothRemoveDevice(ref bluetoothAddress);
            if (removeResult != 0)
                throw new InvalidOperationException($"BluetoothRemoveDevice failed with Windows error {removeResult} (0x{removeResult:X8}).");

            Console.WriteLine("Unpair result: success (BluetoothRemoveDevice returned 0).");
            return;
        }

        string selector = BluetoothDevice.GetDeviceSelectorFromPairingState(unpair);
        Console.WriteLine(unpair ? "Looking for the paired device..." : "Scanning for the device in Bluetooth pairing mode...");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var matches = new List<(DeviceInformation Device, string? Address)>();

        // Fast path (pair by address only): connect to the known address directly
        // instead of waiting for a full inquiry scan (~30 s). If it fails or
        // times out, fall through to the proven snapshot/watcher flow below.
        if (pair && !string.IsNullOrWhiteSpace(address))
        {
            try
            {
                string fastNorm = NormalizeAddress(address);
                if (fastNorm.Length == 12 && ulong.TryParse(fastNorm,
                        System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out ulong fastAddr))
                {
                    Console.WriteLine("Trying direct lookup by Bluetooth address (no scan)...");
                    var fastTask = BluetoothDevice.FromBluetoothAddressAsync(fastAddr).AsTask();
                    if (await Task.WhenAny(fastTask, Task.Delay(TimeSpan.FromSeconds(8))) == fastTask)
                    {
                        BluetoothDevice? fastDevice = await fastTask;
                        if (fastDevice is not null && !fastDevice.DeviceInformation.Pairing.IsPaired)
                        {
                            matches.Add((fastDevice.DeviceInformation, fastNorm));
                            Console.WriteLine($"[{clock.Elapsed.TotalSeconds:F1}s] Direct lookup succeeded.");
                        }
                        else
                            Console.WriteLine($"[{clock.Elapsed.TotalSeconds:F1}s] Direct lookup returned no usable device; falling back to scan.");
                    }
                    else
                        Console.WriteLine($"[{clock.Elapsed.TotalSeconds:F1}s] Direct lookup timed out; falling back to scan.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[{clock.Elapsed.TotalSeconds:F1}s] Direct lookup failed ({ex.GetType().Name}: {ex.Message}); falling back to scan.");
            }
        }

        if (matches.Count == 0)
        {
            DeviceInformationCollection found = await DeviceInformation.FindAllAsync(selector);
            Console.WriteLine($"[{clock.Elapsed.TotalSeconds:F1}s] Initial snapshot returned ({found.Count} devices).");

            foreach (DeviceInformation device in found)
            {
                if (device.Pairing.IsPaired != unpair)
                    continue;

                string? deviceAddress = await GetBluetoothAddressAsync(device);
                bool addressMatches = !string.IsNullOrWhiteSpace(address) &&
                                      NormalizeAddress(deviceAddress) == NormalizeAddress(address);
                bool nameMatches = !string.IsNullOrWhiteSpace(name) &&
                                   string.Equals(device.Name, name, StringComparison.OrdinalIgnoreCase);

                if ((!string.IsNullOrWhiteSpace(address) && addressMatches) ||
                    (!string.IsNullOrWhiteSpace(name) && nameMatches))
                {
                    matches.Add((device, deviceAddress));
                }
            }
        }

        // FindAllAsync can return before a freshly unpaired controller has
        // appeared in the association-endpoint snapshot. For pairing only,
        // keep a DeviceWatcher running briefly so newly discovered advertisements
        // can arrive; retain the same selector and exact address/name matching.
        if (matches.Count == 0 && pair)
        {
            Console.WriteLine("No match in the initial snapshot; waiting up to 15 seconds for Bluetooth discovery...");
            var discovered = await WaitForPairTargetAsync(selector, address, name, TimeSpan.FromSeconds(15));
            if (discovered is not null)
            {
                string? discoveredAddress = await GetBluetoothAddressAsync(discovered);
                matches.Add((discovered, discoveredAddress));
            }
        }

        if (matches.Count == 0)
        {
            string target = !string.IsNullOrWhiteSpace(name) ? $"name '{name}'" : $"address '{address}'";
            if (pair)
                throw new InvalidOperationException($"No unpaired, discoverable Bluetooth device matched {target}. Put the device into Bluetooth pairing mode, then retry.");
            throw new InvalidOperationException($"No paired Bluetooth device matched {target}.");
        }

        if (matches.Count > 1)
        {
            string list = string.Join(Environment.NewLine, matches.Select(m => $"  {m.Device.Name} [{m.Address ?? "address unavailable"}]"));
            throw new InvalidOperationException("More than one device matched. Use its Bluetooth address instead of its name:\n" + list);
        }

        var targetDevice = matches[0].Device;
        string displayAddress = matches[0].Address ?? "address unavailable";

        if (unpair)
        {
            Console.WriteLine($"Unpairing {targetDevice.Name} [{displayAddress}] with the legacy Bluetooth API...");
            string normalized = NormalizeAddress(displayAddress);
            if (normalized.Length != 12 || !ulong.TryParse(normalized,
                    System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out ulong legacyAddress))
                throw new InvalidOperationException("Could not convert the discovered Bluetooth address for legacy unpairing.");
            uint removeResult = NativeMethods.BluetoothRemoveDevice(ref legacyAddress);
            if (removeResult != 0)
                throw new InvalidOperationException($"BluetoothRemoveDevice failed with Windows error {removeResult} (0x{removeResult:X8}).");
            Console.WriteLine("Unpair result: success (BluetoothRemoveDevice returned 0).");
            return;
        }

        Console.WriteLine($"Matched device: Name='{targetDevice.Name}', Address='{displayAddress}'");
        Console.WriteLine($"Pairing flags: IsPaired={targetDevice.Pairing.IsPaired}, CanPair={targetDevice.Pairing.CanPair}");

        if (!targetDevice.Pairing.CanPair && !targetDevice.Pairing.IsPaired)
            Console.WriteLine("NOTE: CanPair=false is advisory here; attempting Custom.PairAsync anyway because the device is discoverable and can be paired manually in Windows.");

        DeviceInformationCustomPairing customPairing = targetDevice.Pairing.Custom;
        TypedEventHandler<DeviceInformationCustomPairing, DevicePairingRequestedEventArgs> handler =
            (sender, eventArgs) =>
            {
                Console.WriteLine($"PairingRequested event: PairingKind={eventArgs.PairingKind}");
                if (eventArgs.PairingKind == DevicePairingKinds.ConfirmOnly)
                {
                    Console.WriteLine("Accepting ConfirmOnly ceremony.");
                    eventArgs.Accept();
                }
                else
                {
                    Console.WriteLine($"Not accepting unsupported ceremony: {eventArgs.PairingKind}");
                }
            };

        customPairing.PairingRequested += handler;
        try
        {
            Console.WriteLine($"[{clock.Elapsed.TotalSeconds:F1}s] Calling Custom.PairAsync(ConfirmOnly, None)...");
            DevicePairingResult pairResult;
            try
            {
                pairResult = await customPairing.PairAsync(
                    DevicePairingKinds.ConfirmOnly,
                    DevicePairingProtectionLevel.None);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"PAIR API THREW: Type={ex.GetType().FullName}");
                Console.Error.WriteLine($"HRESULT=0x{ex.HResult:X8} ({ex.HResult})");
                Console.Error.WriteLine($"Message={ex.Message}");
                Console.Error.WriteLine("Stage=Custom.PairAsync(ConfirmOnly, None)");
                throw new InvalidOperationException("Windows threw during the custom pairing call; see diagnostics above.", ex);
            }

            Console.WriteLine($"[{clock.Elapsed.TotalSeconds:F1}s] PairAsync returned: Status={pairResult.Status}");
            Console.WriteLine($"PairAsync returned: ProtectionLevelUsed={pairResult.ProtectionLevelUsed}");
            if (pairResult.Status != DevicePairingResultStatus.Paired &&
                pairResult.Status != DevicePairingResultStatus.AlreadyPaired)
                throw new InvalidOperationException($"Custom pairing returned unsuccessful status: {pairResult.Status}.");

            Console.WriteLine($"Pair result: {pairResult.Status}.");
            Console.WriteLine("Windows reports the device as paired. Verify that the device connects and functions as expected.");
        }
        finally
        {
            customPairing.PairingRequested -= handler;
        }
    }

    private static bool HasSwitch(string[] args, string key) =>
        args.Any(a => a.Equals(key, StringComparison.OrdinalIgnoreCase) ||
                      a.StartsWith(key, StringComparison.OrdinalIgnoreCase) && a.Length > key.Length && key != "-u");

    private static string? GetValue(string[] args, string key)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                // Support the conventional separated form: -b "AA:BB:..."
                if (i + 1 < args.Length && !args[i + 1].StartsWith("-", StringComparison.Ordinal))
                    return args[i + 1].Trim('"');
                return null;
            }

            if (arg.StartsWith(key, StringComparison.OrdinalIgnoreCase) && arg.Length > key.Length)
            {
                string value = arg[key.Length..];
                if (value.StartsWith("=", StringComparison.Ordinal)) value = value[1..];
                return value.Trim('"');
            }
        }
        return null;
    }

    private static async Task<DeviceInformation?> WaitForPairTargetAsync(
        string selector, string? address, string? name, TimeSpan timeout)
    {
        var completion = new TaskCompletionSource<DeviceInformation?>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var watcher = DeviceInformation.CreateWatcher(
            selector,
            new[] { AddressProperty },
            DeviceInformationKind.AssociationEndpoint);

        watcher.Added += async (sender, device) =>
        {
            try
            {
                string? deviceAddress = await GetBluetoothAddressAsync(device);
                bool addressMatches = !string.IsNullOrWhiteSpace(address) &&
                    NormalizeAddress(deviceAddress) == NormalizeAddress(address);
                bool nameMatches = !string.IsNullOrWhiteSpace(name) &&
                    string.Equals(device.Name, name, StringComparison.OrdinalIgnoreCase);

                if ((!string.IsNullOrWhiteSpace(address) && addressMatches) ||
                    (!string.IsNullOrWhiteSpace(name) && nameMatches))
                    completion.TrySetResult(device);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Discovery event error: {ex.GetType().Name}: {ex.Message}");
            }
        };

        watcher.EnumerationCompleted += (sender, args) =>
        {
            // Enumeration completion does not end Bluetooth discovery. The
            // timeout remains authoritative because devices can be added later.
        };

        watcher.Start();
        try
        {
            Task completed = await Task.WhenAny(completion.Task, Task.Delay(timeout));
            return completed == completion.Task ? await completion.Task : null;
        }
        finally
        {
            try
            {
                if (watcher.Status == DeviceWatcherStatus.Started ||
                    watcher.Status == DeviceWatcherStatus.EnumerationCompleted)
                    watcher.Stop();
            }
            catch
            {
                // Preserve the pairing result/error; watcher cleanup is best effort.
            }
        }
    }

    private static string NormalizeAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return string.Empty;
        return new string(address.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
    }

    private static async Task<string?> GetBluetoothAddressAsync(DeviceInformation device)
    {
        if (device.Properties.TryGetValue(AddressProperty, out object? value) && value is string address)
            return address;

        // Some Bluetooth stacks omit the AEP address from the initial property
        // bag. Resolve the classic Bluetooth object as a fallback.
        try
        {
            BluetoothDevice? bluetoothDevice = await BluetoothDevice.FromIdAsync(device.Id);
            return bluetoothDevice?.BluetoothAddress.ToString("X12");
        }
        catch
        {
            return null;
        }
    }
}
