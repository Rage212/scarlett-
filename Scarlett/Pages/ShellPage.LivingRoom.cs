using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        /// <summary>The living-room menu button as hints name it (Settings → In game → Menu button).</summary>
        private static string MenuButtonName => SettingsStore.Data.XboxButtonMenu ? "the Xbox button" : "View + Menu";

        private void OpenRunningGames()
        {
            var panel = new PadPanel(PanelSide.Left, "Running games", "Switch games or close one that is stuck.", 440);
            var games = PowerService.RunningGames();
            panel.List.SetRows(games.Length == 0 ? new[] { PadRow.Section("No library games are running") }
                : games.Select(game => new PadRow { Label = game.Name, OpensPage = true, Invoke = () => OpenRunningGame(game) }));
            PushSettingsPage(panel, "Running games");
        }

        private void OpenRunningGame(Game game)
        {
            var panel = new PadPanel(PanelSide.Left, "Running game", game.Name, 440);
            panel.List.SetRows(new PadRow[]
            {
                new() { Label = "Return to game", Invoke = () => { CloseAllPanels(); ReturnToRunning(game); } },
                new() { Label = "Ask game to close", Invoke = () => { GameSession.RequestClose(game); ShowToast("Sent a close request"); } },
                new() { Label = "Force close game", Invoke = () => Confirm(PanelSide.Left,
                    $"Close {game.Name} immediately? Unsaved progress will be lost.", "Force close",
                    () => { GameSession.ForceClose(game); CloseAllPanels(); }) },
            });
            PushSettingsPage(panel, game.Name);
        }

        private void RepairScarlett() => Confirm(PanelSide.Full,
            "Download the latest verified Scarlett installer to repair this installation? Setup will ask before replacing files.",
            "Download repair installer", async () =>
            {
                if (_updating) return;
                _updating = true;
                ForkRelease? release = null;
                try
                {
                    ShowToast("Checking for a repair installer…", spinner: true, ms: 15000);
                    release = await UpdateCheck.RepairReleaseAsync();
                    if (release == null) ShowToast("There’s no verified repair installer for this version and architecture.");
                }
                catch (Exception ex) { DebugLogger.Log($"[Update] repair check failed: {ex.Message}"); ShowToast("Couldn’t check for a repair installer."); }
                finally { _updating = false; }
                if (release != null) InstallUpdate(release);
            });

        private void OpenStoreSetup()
        {
            const string xboxStore = "ms-windows-store://pdp/?productid=9MV0B5HZVK9Z";
            const string gamingServices = "ms-windows-store://pdp/?productid=9MWPM2CQNLHN";
            var panel = new PadPanel(PanelSide.Full, "Store setup", $"Press {MenuButtonName} or Ctrl + Shift + H to get back to Scarlett.", settingsRows: true);
            panel.List.SetRows(new PadRow[]
            {
                new() { Label = "Steam", Detail = "Sign in to the Steam client. Use Steam’s phone sign-in when offered.",
                    Invoke = () => _ = OpenUriAsync(GameSources.SteamAppsFolders().Count > 0
                        ? "steam://open/main" : "https://store.steampowered.com/about/") },
                new() { Label = "Epic Games", Detail = "Link an account to see and install your games.", Invoke = () => OpenEpicSignIn(null) },
                new() { Label = "Xbox and Game Pass", Detail = "Sign in to the Xbox app for game installs.",
                    Invoke = () => _ = OpenUriAsync(IsStorePackageInstalled("Microsoft.GamingApp") ? "xbox://" : xboxStore) },
                new() { Label = "Gaming Services", Detail = "Open the Microsoft Store entry for installation or updates.",
                    Value = () => IsStorePackageInstalled("Microsoft.GamingServices") ? "Installed" : "Missing",
                    Invoke = () => _ = OpenUriAsync(gamingServices) },
                new() { Label = "GOG Galaxy", Detail = "Install or sign in to GOG Galaxy to manage GOG downloads.",
                    Invoke = () => _ = OpenUriAsync("https://www.gog.com/galaxy") },
                new() { Label = "Refresh library", Invoke = async () => { await LibraryService.ForceRefreshAsync(); ShowToast("Library refreshed"); } },
            });
            PushSettingsPage(panel, "Store setup");
        }

        private static bool IsStorePackageInstalled(string packageName)
        {
            try
            {
                return new Windows.Management.Deployment.PackageManager().FindPackagesForUser(string.Empty)
                    .Any(package => package.Id.Name == packageName);
            }
            catch { return false; }
        }

        private async void OpenPhoneCheckout(string checkout)
        {
            if (!Uri.TryCreate(checkout, UriKind.Absolute, out var original)) return;
            Uri? phone = original.Scheme switch
            {
                "https" => original,
                "steam" when original.Host == "store" => new Uri("https://store.steampowered.com/app/" + original.AbsolutePath.Trim('/')),
                "ms-windows-store" when original.Query.StartsWith("?productid=", StringComparison.OrdinalIgnoreCase)
                    => new Uri("https://apps.microsoft.com/detail/" + Uri.EscapeDataString(original.Query[11..])),
                _ => null,
            };
            if (phone == null) { await OpenUriAsync(original.AbsoluteUri); return; }
            var panel = new PadPanel(PanelSide.Right, "Open on your phone", phone.Host, 440);
            var code = new Image { Width = 210, Height = 210, HorizontalAlignment = HorizontalAlignment.Center };
            panel.Extra = code;
            panel.List.SetRows(new PadRow[]
            {
                new() { Label = "Refresh owned games", Detail = "Use this after completing checkout.", Invoke = async () =>
                    {
                        await LoadOwnedAsync(force: true);
                        await LibraryService.ForceRefreshAsync();
                        panel.Back?.Invoke();
                        if (_pageOpen) RefreshGamePage();
                    } },
                new() { Label = "Open on this PC", Detail = $"Press Ctrl + Shift + H or {MenuButtonName} to return.", Invoke = () => _ = OpenUriAsync(original.AbsoluteUri) },
            });
            PushSettingsPage(panel, "Checkout");
            try { await ShowPhoneCodeAsync(code, phone); }
            catch (Exception ex) { DebugLogger.Log($"[Store] QR code: {ex.GetType().Name}"); ShowToast("Couldn’t create a phone link."); }
        }

        private static string LauncherDisplayName()
        {
            ulong chosen = SettingsStore.Data.LivingRoomDisplay;
            if (chosen != 0)
                foreach (var (display, index) in DisplayArea.FindAll().Select((area, index) => (area, index)))
                    if (display.DisplayId.Value == chosen) return L10n.Format("Display0", index + 1);
            return L10n.Get("WindowsMainDisplay");
        }

        internal static async Task ShowPhoneCodeAsync(Image image, Uri uri)
        {
            byte[] png = PngByteQRCodeHelper.GetQRCode(uri.AbsoluteUri, QRCodeGenerator.ECCLevel.M, 6);
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using var writer = new Windows.Storage.Streams.DataWriter(stream);
            writer.WriteBytes(png);
            await writer.StoreAsync();
            writer.DetachStream();
            stream.Seek(0);
            var picture = new BitmapImage();
            await picture.SetSourceAsync(stream);
            image.Source = picture;
        }

        private void OpenDiagnosticLog()
        {
            string[] lines;
            try { lines = DebugLogger.RecentLines(); }
            catch (IOException) { ShowToast("Couldn’t read the latest log."); return; }
            var panel = new PadPanel(PanelSide.Full, "Recent log", "Latest entries first", settingsRows: true);
            var rows = new List<PadRow>
            {
                new() { Label = "Copy recent log", Enabled = lines.Length > 0, Invoke = () =>
                    {
                        var data = new DataPackage();
                        data.SetText(string.Join(Environment.NewLine, lines));
                        Clipboard.SetContent(data);
                        ShowToast("Log copied");
                    } }
            };
            if (lines.Length == 0) rows.Add(PadRow.Section("No log entries yet"));
            rows.AddRange(lines.Reverse().Select(line => new PadRow { Label = line, PreviewDetail = line }));
            panel.List.SetRows(rows);
            PushSettingsPage(panel, "Recent log", wide: true);
        }

        private void OpenLivingRoomQuickSettings()
        {
            var panel = new PadPanel(PanelSide.Left, "Quick Settings", "Living-room PC", 440);
            panel.List.SetRows(new PadRow[]
            {
                new() { Label = "Audio output", Detail = "Switch between the TV, speakers, and headphones.", Invoke = OpenAudioOutputs },
                new() { Label = "Launcher display", Detail = "Choose which display Scarlett opens on.", Invoke = OpenLauncherDisplays },
                new() { Label = "Wi-Fi", Value = NetworkStatus, Invoke = OpenWiFi },
                new() { Label = "Bluetooth", Detail = "Pair a controller or headset.", Invoke = OpenBluetooth },
                new() { Label = "Controllers", Detail = "Check that Windows sees your gamepads.", Invoke = OpenConnectedPads },
            });
            PushSettingsPage(panel, "Quick Settings");
        }

        private static string NetworkStatus()
        {
            try
            {
                var profile = NetworkInformation.GetInternetConnectionProfile();
                return profile?.WlanConnectionProfileDetails?.GetConnectedSsid()
                    ?? (profile == null ? "Offline" : "Connected");
            }
            catch { return "Unavailable"; }
        }

        private void OpenLauncherDisplays()
        {
            var panel = new PadPanel(PanelSide.Left, "Quick Settings", "Launcher display", 440);
            var rows = new List<PadRow>
            {
                new() { Label = "Windows main display", Value = () => SettingsStore.Data.LivingRoomDisplay == 0 ? "Selected" : "",
                    Invoke = () => SelectDisplay(0) },
            };
            foreach (var (display, index) in DisplayArea.FindAll().Select((area, index) => (area, index)))
            {
                ulong id = display.DisplayId.Value;
                var size = display.OuterBounds;
                rows.Add(new PadRow
                {
                    Label = $"Display {index + 1}",
                    Detail = $"{size.Width} × {size.Height}" + (display.IsPrimary ? " · Main display" : ""),
                    Value = () => SettingsStore.Data.LivingRoomDisplay == id ? "Selected" : "",
                    Invoke = () => SelectDisplay(id),
                });
            }
            panel.List.SetRows(rows);
            PushSettingsPage(panel, "Launcher display");

            void SelectDisplay(ulong id)
            {
                SettingsStore.Data.LivingRoomDisplay = id;
                SettingsStore.Save();
                panel.List.RefreshValues();
            }
        }

        private async void OpenAudioOutputs()
        {
            var panel = ManagedPanel("Audio output");
            var rows = new List<PadRow>();
            try
            {
                var outputs = await Task.Run(AudioOutput.List);
                rows.AddRange(outputs.Select(output => new PadRow
                {
                    Label = output.Name,
                    Value = () => CurrentOutput() == output.Id ? "Current output" : "",
                    Invoke = () =>
                    {
                        try { AudioOutput.Select(output.Id); panel.List.RefreshValues(); }
                        catch (Exception ex) { DebugLogger.Log($"[Audio] {ex.Message}"); ShowToast("Couldn’t switch audio. Try Windows sound settings."); }
                    },
                }));
            }
            catch (Exception ex) { DebugLogger.Log($"[Audio] {ex.Message}"); }
            rows.Add(WindowsSettingsRow("Windows sound settings", "ms-settings:sound"));
            panel.List.SetRows(rows);

            static string? CurrentOutput()
            {
                try { return AudioOutput.Current; }
                catch { return null; }
            }
        }

        private async void OpenWiFi()
        {
            var panel = ManagedPanel("Wi-Fi");
            var rows = new List<PadRow>();
            try
            {
                var adapters = await DeviceInformation.FindAllAsync(WiFiAdapter.GetDeviceSelector());
                if (adapters.Count == 0) rows.Add(PadRow.Section("Windows has no Wi-Fi adapter"));
                else if (await WiFiAdapter.RequestAccessAsync() != WiFiAccessStatus.Allowed)
                    rows.Add(WindowsSettingsRow("Allow Wi-Fi scanning in location settings", "ms-settings:privacy-location"));
                else
                {
                    var adapter = await WiFiAdapter.FromIdAsync(adapters[0].Id);
                    await adapter.ScanAsync();
                    foreach (var network in adapter.NetworkReport.AvailableNetworks
                        .Where(network => !string.IsNullOrWhiteSpace(network.Ssid))
                        .OrderByDescending(network => network.SignalBars)
                        .DistinctBy(network => (network.Ssid, network.SecuritySettings.NetworkAuthenticationType)))
                    {
                        rows.Add(new PadRow
                        {
                            Label = network.Ssid, Detail = $"Signal {network.SignalBars}/5",
                            Value = () => NetworkStatus() == network.Ssid ? "Connected" : "",
                            Invoke = () => ConnectWiFi(panel, adapter, network),
                        });
                    }
                    if (rows.Count == 0) rows.Add(PadRow.Section("No networks found"));
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[WiFi] {ex.GetType().Name}"); rows.Add(PadRow.Section("Couldn’t scan for networks")); }
            rows.Add(new PadRow { Label = "Scan again", Invoke = () => { panel.Back?.Invoke(); OpenWiFi(); } });
            rows.Add(WindowsSettingsRow("Windows network settings", "ms-settings:network-wifi"));
            panel.List.SetRows(rows);
        }

        private void ConnectWiFi(PadPanel list, WiFiAdapter adapter, WiFiAvailableNetwork network)
        {
            if (NetworkStatus() == network.Ssid) return;
            if (network.SecuritySettings.NetworkAuthenticationType == NetworkAuthenticationType.Open80211)
            {
                _ = Connect(null);
                return;
            }

            var password = new PasswordBox { PlaceholderText = "Network password", Margin = new Thickness(12, 4, 12, 12) };
            var panel = new PadPanel(PanelSide.Full, network.Ssid, "Wi-Fi password", settingsRows: true) { Extra = password };
            void Submit()
            {
                if (password.Password.Length == 0) return;
                var credential = new PasswordCredential { Password = password.Password };
                password.Password = "";
                panel.Back?.Invoke();
                _ = Connect(credential);
            }
            password.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Submit(); }
            };
            panel.Closed += OnScreenKeyboard.Hide;
            panel.List.SetRows(new PadRow[]
            {
                new() { Label = "Enter password", Invoke = () => { password.Focus(FocusState.Programmatic); OnScreenKeyboard.Show(); } },
                new() { Label = "Connect", Invoke = Submit },
            });
            PushSettingsPage(panel, "Wi-Fi password");

            async Task Connect(PasswordCredential? credential)
            {
                try
                {
                    ShowToast($"Connecting to {network.Ssid}…", spinner: true);
                    var result = credential == null
                        ? await adapter.ConnectAsync(network, WiFiReconnectionKind.Automatic)
                        : await adapter.ConnectAsync(network, WiFiReconnectionKind.Automatic, credential);
                    ShowToast(result.ConnectionStatus == WiFiConnectionStatus.Success
                        ? $"Connected to {network.Ssid}" : "Couldn’t connect. Check the password or use Windows network settings.");
                    list.List.RefreshValues();
                }
                catch (Exception ex) { DebugLogger.Log($"[WiFi] {ex.GetType().Name}"); ShowToast("Wi-Fi connection failed."); }
            }
        }

        private async void OpenBluetooth()
        {
            var panel = ManagedPanel("Bluetooth", "Put your controller or headset in pairing mode.");
            var rows = new List<PadRow>
            {
                new() { Label = "Scan again", Invoke = () => { panel.Back?.Invoke(); OpenBluetooth(); } },
                WindowsSettingsRow("Windows Bluetooth settings", "ms-settings:bluetooth"),
            };
            try
            {
                var selectors = new[] { BluetoothDevice.GetDeviceSelectorFromPairingState(false),
                    BluetoothLEDevice.GetDeviceSelectorFromPairingState(false) };
                var nearby = await Task.WhenAll(selectors.Select(async selector =>
                    await DeviceInformation.FindAllAsync(selector, null, DeviceInformationKind.AssociationEndpoint)));
                rows.InsertRange(0, nearby.SelectMany(devices => devices)
                    .Where(device => device.Pairing.CanPair && !string.IsNullOrWhiteSpace(device.Name))
                    .DistinctBy(device => device.Id).OrderBy(device => device.Name).Select(device => new PadRow
                    {
                        Label = device.Name, Value = () => device.Pairing.IsPaired ? "Paired" : "",
                        Invoke = async () =>
                        {
                            if (device.Pairing.IsPaired) return;
                            try
                            {
                                var result = await device.Pairing.PairAsync();
                                ShowToast(result.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired
                                    ? $"{device.Name} is paired" : $"Pairing ended ({result.Status}). Try scanning again.");
                                panel.List.RefreshValues();
                            }
                            catch (Exception ex) { DebugLogger.Log($"[Bluetooth] {ex.GetType().Name}"); ShowToast("Bluetooth pairing failed."); }
                        },
                    }));
                if (rows.Count == 2) rows.Insert(0, PadRow.Section("No devices in pairing mode"));
            }
            catch (Exception ex) { DebugLogger.Log($"[Bluetooth] {ex.GetType().Name}"); rows.Insert(0, PadRow.Section("Bluetooth scanning unavailable")); }
            panel.List.SetRows(rows);
        }

        private void OpenConnectedPads()
        {
            var panel = new PadPanel(PanelSide.Left, "Controllers",
                "Turn your controller on to reconnect. Use Bluetooth to pair a new controller.", 440);
            void Refresh()
            {
                var pads = Windows.Gaming.Input.RawGameController.RawGameControllers
                    .Where(pad => Windows.Gaming.Input.Gamepad.FromGameController(pad) != null)
                    .Select(pad => new PadRow { Label = pad.DisplayName, Value = () => "Connected", Enabled = false }).ToList();
                if (pads.Count == 0) pads.Add(PadRow.Section("No compatible controller connected"));
                pads.Add(new PadRow { Label = "Refresh", Invoke = Refresh });
                pads.Add(new PadRow { Label = "Pair via Bluetooth", Invoke = OpenBluetooth });
                panel.List.SetRows(pads, Math.Max(0, panel.List.Index));
            }
            Refresh();
            PushSettingsPage(panel, "Controllers");
        }

        private PadPanel ManagedPanel(string title, string? detail = null)
        {
            var panel = new PadPanel(PanelSide.Left, title, detail ?? "", 460);
            panel.List.SetRows(new[] { PadRow.Section("Checking…") });
            PushSettingsPage(panel, title);
            return panel;
        }

        private PadRow WindowsSettingsRow(string label, string uri) => new()
        {
            Label = label, Detail = $"Press {MenuButtonName} or Ctrl + Shift + H to return.",
            Invoke = () => _ = OpenUriAsync(uri),
        };
    }
}
