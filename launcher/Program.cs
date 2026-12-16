// iFruit Revival launcher: starts the local server and the game link at once, builds the patched iFruit
// APK from the user's own files and installs it on the phone through adb.
//
// Command line (for development): iFruitRevival.exe --build <apk> <main.98 obb> <patch.143 obb>
// builds output\ without opening the window and prints the log to the console it was started from;
// iFruitRevival.exe --install [adb serial] installs that build (never removes an app signed with another key);
// iFruitRevival.exe --key-only <apk> only writes ifruit-platform-key.txt.
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace IFruitRevival.Launcher
{
    static class Program
    {
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--build")
            {
                AttachConsole(-1);
                if (args.Length != 4) { Console.WriteLine("usage: --build <apk> <main obb> <patch obb>"); return 2; }
                try
                {
                    ApkBuilder.Build(args[1], args[2], args[3], Console.WriteLine, CancellationToken.None);
                    return 0;
                }
                catch (Exception e) { Console.WriteLine("Build failed: " + e.Message); return 1; }
            }
            if (args.Length > 0 && args[0] == "--key-only")
            {
                AttachConsole(-1);
                if (args.Length != 2) { Console.WriteLine("usage: --key-only <apk>"); return 2; }
                try { ApkBuilder.ExtractPlatformKey(args[1]); Console.WriteLine("Wrote " + ApkBuilder.PlatformKeyFile + "."); return 0; }
                catch (Exception e) { Console.WriteLine("Failed: " + e.Message); return 1; }
            }
            if (args.Length > 0 && args[0] == "--install")
            {
                AttachConsole(-1);
                try
                {
                    var devices = PhoneInstaller.Devices(Console.WriteLine);
                    var d = args.Length > 1 ? devices.Find(x => x.Serial == args[1]) : devices.Find(x => x.State == "device");
                    if (d == null) { Console.WriteLine("No phone found."); return 1; }
                    PhoneInstaller.Install(d, GameLink.ServerUrl, () => false, Console.WriteLine, CancellationToken.None);
                    return 0;
                }
                catch (Exception e) { Console.WriteLine("Install failed: " + e.Message); return 1; }
            }

            using (var single = new Mutex(true, "IFruitRevivalLauncher", out bool first))
            {
                if (!first)
                {
                    MessageBox.Show("iFruit Revival is already open.", "iFruit Revival", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
                return 0;
            }
        }
    }
}
