using System.Windows;

namespace OdySee.HubApp
{
    /// <summary>Settings → Devices: the Samsung Odyssey 3D (connected, USB cable for the eye tracker, 3D state, Samsung's 3D software).</summary>
    public partial class MainWindow
    {
        private void OdysseyRescan_Click(object sender, RoutedEventArgs e) => UpdateOdysseyDevice();

        /// <summary>Fills the Odyssey line on the Devices page (the window and the 3D view read the same text).</summary>
        private void UpdateOdysseyDevice()
        {
            if (TxtOdysseyDevice == null) return;
            var lines = new List<string>();
            try
            {
                var ody = OdySee.Displays.MonitorIdentity.Enumerate().Where(m => IsOdyssey3D(m.AdapterDevice)).ToList();
                if (ody.Count == 0)
                {
                    TxtOdysseyDevice.Text = Lang.T("Not connected. Connect the monitor's video cable and its USB cable to this PC.");
                    return;
                }
                foreach (var m in ody) lines.Add("● " + (string.IsNullOrWhiteSpace(m.FriendlyName) ? "Odyssey 3D" : m.FriendlyName) + "   (" + m.AdapterDevice + ")");
                bool? usb = OdySee.Displays.OdysseyUsb.Connected();
                lines.Add(Lang.T("USB cable (eye tracking): ") + (usb == true ? Lang.T("connected") : usb == false ? Lang.T("missing: without it the screen cannot show 3D") : Lang.T("unknown")));
                string state = RunHero3D?.Text;
                lines.Add(Lang.T("3D: ") + (state is "ON" or "on" or "On" ? Lang.T("on") : state == "—" || string.IsNullOrEmpty(state) ? Lang.T("monitor not answering") : Lang.T("off")));
                lines.Add(Lang.T("Samsung's 3D software (LeiaSR): ") + (OdySee.Proxy.HubInstallation.SrPlatformInstalled ? Lang.T("installed") : Lang.T("missing")));
            }
            catch (Exception ex) { lines.Add(ex.Message); }
            TxtOdysseyDevice.Text = string.Join("\n", lines);
        }
    }
}
