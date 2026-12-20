using System;
using System.Windows.Forms;
using SysDeck.Core;
using SysDeck.UI;

namespace SysDeck
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Application.ThreadException += (s, e) => TaskbarStrip.Log("thread exception: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => TaskbarStrip.Log("domain exception: " + e.ExceptionObject);

            var settings = AppSettings.Load();

            using var sampler = new Sampler(settings.FanSensors);
            using var strip = new TaskbarStrip(sampler, settings);
            using var tray = new TrayApp(strip, sampler, settings);

            Application.Run(strip);
        }
    }
}
