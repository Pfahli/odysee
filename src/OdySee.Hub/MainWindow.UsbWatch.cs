using System.Windows;
using System.Windows.Threading;

namespace OdySee.HubApp
{
    /// <summary>
    /// Watches the Odyssey 3D's USB upstream cable (its eye tracker on USB, VID 04E8 PID 20D7/20D8) while the Hub runs:
    /// a warning banner on every page and a tray notification when the cable goes missing. Only when an Odyssey 3D
    /// monitor is attached (over DisplayPort/HDMI) at all.
    /// </summary>
    public partial class MainWindow
    {
        private readonly DispatcherTimer _usbTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private bool? _usbWasOk;
        private bool _odysseyAttached;
        private DateTime _odysseyCheckedAt = DateTime.MinValue;
        private bool _usbChecking;

        private void InitUsbWatch()
        {
            _usbTimer.Tick += async (_, __) => await CheckUsbAsync();
            _usbTimer.Start();
            _ = CheckUsbAsync();
        }

        private async Task CheckUsbAsync(bool force = false)
        {
            if (_usbChecking) return;
            _usbChecking = true;
            try
            {
                // which monitors are attached changes rarely (and reading EDIDs costs more): every 10 s
                bool refreshMonitors = force || DateTime.UtcNow - _odysseyCheckedAt > TimeSpan.FromSeconds(10);
                var (attached, usb) = await Task.Run(() => (refreshMonitors ? OdysseyConnected() : _odysseyAttached, OdySee.Displays.OdysseyUsb.Connected()));
                if (refreshMonitors) { _odysseyAttached = attached; _odysseyCheckedAt = DateTime.UtcNow; }

                bool missing = _odysseyAttached && usb == false;
                BannerUsb.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
                bool ok = !missing;
                if (_usbWasOk != ok)
                {
                    if (missing)
                    {
                        Log("USB: the Odyssey 3D's USB cable is not connected (no eye tracking, no 3D)");
                        try { _tray?.ShowBalloonTip(5000, "Odyssey 3D: USB cable not connected", "Without the USB upstream cable there is no eye tracking and no 3D. Connect the monitor's USB-B port to the PC.", System.Windows.Forms.ToolTipIcon.Warning); } catch { }
                    }
                    else if (_usbWasOk == false) Log("USB: the Odyssey 3D's USB cable is connected again");
                    _usbWasOk = ok;
                }
            }
            catch { }
            finally { _usbChecking = false; }
        }

        private async void UsbCheckAgain_Click(object sender, RoutedEventArgs e) => await CheckUsbAsync(force: true);
    }
}
