// ApkBuilder.cs — builds the patched iFruit APK from the user's own copy of the original files.
//
// Inputs (picked by the user, never part of this repository):
//   iFruit 1.11.44.3 APK (Google Play, Dec 2019)
//   main.98.com.rockstargames.ifruit.obb  — main OBB from 1.10.40.4 (same size as 1.11's lost main.145)
//   patch.143.com.rockstargames.ifruit.obb — 192-byte placeholder patch OBB from 1.10.40.4
// Output (output\ next to the launcher):
//   ifruit-revival.apk, main.145.com.rockstargames.ifruit.obb, patch.145.com.rockstargames.ifruit.obb
// It also writes ifruit-platform-key.txt next to the launcher: the app's request-body key, read from the
// user's APK, which the server needs to read encrypted requests (license plates).
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

namespace IFruitRevival.Launcher
{
    public static class ApkBuilder
    {
        public const string ApkSha256 = "14a114acb81b11c33c737ac13f6e327223a39d4ac394120cdce78c06bae345a0";
        public const long MainObbSize = 131418876;
        public const string MainObbSha256 = "2939d44c04d8d3f7a01fc519cc436cf903c7f896d8417527069d532fafd39996";
        public const long PatchObbSize = 192;
        public const string Package = "com.rockstargames.ifruit";
        public const string MainObbName = "main.145." + Package + ".obb";
        public const string PatchObbName = "patch.145." + Package + ".obb";
        public const string ApkName = "ifruit-revival.apk";
        public const string PlatformKeyFile = "ifruit-platform-key.txt";

        static string Base => AppDomain.CurrentDomain.BaseDirectory;
        public static string OutputDir => Path.Combine(Base, "output");
        static string WorkDir => Path.Combine(Base, "work");
        // Created on the first build; keep it, or later builds cannot be installed over the first one.
        public static string Keystore => Path.Combine(Base, "ifruit-revival.keystore");
        const string KeyAlias = "choprevival", KeyPass = "choprevival"; // local signing key only

        const string Redirect = "    invoke-static {p1}, Lcom/ifruitrevival/Redirect;->rewrite(Ljava/lang/String;)Ljava/lang/String;\n\n    move-result-object p1\n";
        const string LogBody = "    invoke-static {p1}, Lcom/ifruitrevival/Redirect;->log(Ljava/lang/String;)V\n\n    return-void\n";
        const string LogBodyStatic = "    invoke-static {p0}, Lcom/ifruitrevival/Redirect;->log(Ljava/lang/String;)V\n\n    return-void\n";

        // (file in the apktool output, exact old text, new text). Each old text must occur once.
        static readonly (string File, string Old, string New)[] TextPatches =
        {
            // 1. Redirect every request made through the Java HTTP layer to the server in server.txt.
            ("smali/com/rockstargames/hal/andHttp.smali",
             ".method public static AsyncGET(ILjava/lang/String;Ljava/lang/String;)V\n    .locals 4\n",
             ".method public static AsyncGET(ILjava/lang/String;Ljava/lang/String;)V\n    .locals 4\n\n" + Redirect),
            ("smali/com/rockstargames/hal/andHttp.smali",
             ".method public static GET(ILjava/lang/String;Ljava/lang/String;)V\n    .locals 4\n",
             ".method public static GET(ILjava/lang/String;Ljava/lang/String;)V\n    .locals 4\n\n" + Redirect),
            ("smali/com/rockstargames/hal/andHttp.smali",
             ".method public static HEAD(ILjava/lang/String;)V\n    .locals 2\n",
             ".method public static HEAD(ILjava/lang/String;)V\n    .locals 2\n\n" + Redirect),
            ("smali/com/rockstargames/hal/andHttp.smali",
             ".method public static POST(ILjava/lang/String;Ljava/lang/String;[B)V\n    .locals 5\n",
             ".method public static POST(ILjava/lang/String;Ljava/lang/String;[B)V\n    .locals 5\n\n" + Redirect),
            // 2. Turn the empty HTTP / presence log stubs into logcat output (tag IFruitRevival).
            ("smali/com/rockstargames/hal/andHttp.smali",
             ".method public static log(Ljava/lang/String;)V\n    .locals 0\n\n    return-void\n",
             ".method public static log(Ljava/lang/String;)V\n    .locals 0\n\n" + LogBodyStatic),
            ("smali/com/rockstargames/hal/PresenceConnection.smali",
             ".method private pLog(Ljava/lang/String;)V\n    .locals 0\n\n    return-void\n",
             ".method private pLog(Ljava/lang/String;)V\n    .locals 0\n\n" + LogBody),
            // 3. Accept the 192-byte placeholder patch OBB instead of the 170282-byte patch.145.
            ("smali/com/rockstargames/hal/andFile.smali",
             "    const-wide/32 v11, 0x2992a\n",
             "    const-wide/16 v11, 0xc0\n"),
            // 4. Do not block start-up on WRITE_EXTERNAL_STORAGE (reading our own OBB dir needs no permission).
            ("smali/com/rockstargames/ifruit/StartupActivity.smali",
             "invoke-static {p0, p1}, Landroid/support/v4/content/ContextCompat;->checkSelfPermission(Landroid/content/Context;Ljava/lang/String;)I\n\n    move-result v0\n",
             "invoke-static {p0, p1}, Landroid/support/v4/content/ContextCompat;->checkSelfPermission(Landroid/content/Context;Ljava/lang/String;)I\n\n    move-result v0\n\n    const/4 v0, 0x0\n"),
            // 5. Manifest: cleartext HTTP, run-as (used to copy the OBB and write server.txt), and no heap
            //    pointer tagging (Android 12+ MTE/TBI breaks this 2019 .so's refcounted views).
            ("AndroidManifest.xml",
             "<application android:allowBackup=\"true\"",
             "<application android:usesCleartextTraffic=\"true\" android:debuggable=\"true\" " +
             "android:allowNativeHeapPointerTagging=\"false\" android:allowBackup=\"true\""),
            // 6. Auto-sized labels measured their width from the glyph ink bounds, narrower than the advance
            //    width the TextView draws: the last letter was cut ("PESO" showed as "PESC").
            ("smali/com/rockstargames/hal/andLabel.smali",
             "    invoke-virtual {v4}, Landroid/graphics/Rect;->width()I\n\n    move-result v5\n\n    add-int/lit8 v5, v5, 0x2\n",
             "    invoke-virtual {v2, v5}, Landroid/graphics/Paint;->measureText(Ljava/lang/String;)F\n\n" +
             "    move-result v5\n\n    float-to-int v5, v5\n\n    add-int/lit8 v5, v5, 0x4\n"),
            // 7. Let the main screen use the area beside the camera cut-out (Android 9+).
            ("AndroidManifest.xml",
             "android:name=\"com.rockstargames.ifruit.MainActivity\" android:resizeableActivity=\"false\" " +
             "android:screenOrientation=\"sensorPortrait\" android:theme=\"@android:style/Theme.NoTitleBar.Fullscreen\"",
             "android:name=\"com.rockstargames.ifruit.MainActivity\" android:resizeableActivity=\"false\" " +
             "android:screenOrientation=\"sensorPortrait\" android:theme=\"@style/RevivalFullscreen\""),
            ("res/values/styles.xml",
             "</resources>",
             "    <style name=\"RevivalFullscreen\" parent=\"@android:style/Theme.NoTitleBar.Fullscreen\" />\n</resources>"),
            ("res/values-v28/styles.xml",
             "</resources>",
             "    <style name=\"RevivalFullscreen\" parent=\"@android:style/Theme.NoTitleBar.Fullscreen\">\n" +
             "        <item name=\"android:windowLayoutInDisplayCutoutMode\">shortEdges</item>\n" +
             "    </style>\n</resources>"),
            // 8. Fixed-width labels: narrow the letters of a one-line text that is a little too wide
            //    (LabelFit.smali), and redraw the label's cached bitmap when that changes.
            ("smali/com/rockstargames/hal/andLabel$andLabelImpl.smali",
             ".method protected onDraw(Landroid/graphics/Canvas;)V\n    .locals 12\n\n",
             ".method protected onDraw(Landroid/graphics/Canvas;)V\n    .locals 12\n\n" +
             "    invoke-static {p0}, Lcom/ifruitrevival/LabelFit;->fit(Landroid/widget/TextView;)Z\n\n" +
             "    move-result v0\n\n    if-eqz v0, :revival_fit_done\n\n    const/4 v0, 0x1\n\n" +
             "    iput-boolean v0, p0, Lcom/rockstargames/hal/andLabel$andLabelImpl;->dirtyFlag:Z\n\n" +
             "    :revival_fit_done\n"),
        };

        // Our own classes, embedded from apk/smali/com/ifruitrevival.
        static readonly string[] OwnSmali = { "Redirect.smali", "LabelFit.smali" };

        /// <summary>Checks the three input files; returns an error message, or null when they are right.</summary>
        public static string CheckInputs(string apk, string mainObb, string patchObb, Action<string> log)
        {
            if (!File.Exists(apk)) return "APK not found: " + apk;
            if (!File.Exists(mainObb)) return "main OBB not found: " + mainObb;
            if (!File.Exists(patchObb)) return "patch OBB not found: " + patchObb;
            if (new FileInfo(mainObb).Length != MainObbSize)
                return "The main OBB must be main.98 from iFruit 1.10.40.4 (" + MainObbSize.ToString("N0") + " bytes).";
            if (new FileInfo(patchObb).Length != PatchObbSize)
                return "The patch OBB must be patch.143 from iFruit 1.10.40.4 (192 bytes).";
            log("Checking the APK...");
            if (Tools.Sha256(apk) != ApkSha256)
                return "This APK is not iFruit 1.11.44.3 from Google Play (SHA-256 " + ApkSha256.Substring(0, 12) + "...).";
            log("Checking the main OBB...");
            if (Tools.Sha256(mainObb) != MainObbSha256)
                return "This main OBB is not main.98 from iFruit 1.10.40.4 (SHA-256 " + MainObbSha256.Substring(0, 12) + "...).";
            return null;
        }

        /// <summary>Builds output\ifruit-revival.apk and the OBB copies. Throws on failure.</summary>
        public static void Build(string apk, string mainObb, string patchObb, Action<string> log, CancellationToken cancel)
        {
            string err = CheckInputs(apk, mainObb, patchObb, log);
            if (err != null) throw new InvalidOperationException(err);
            string java = Tools.JavaExe() ?? throw new InvalidOperationException("Java was not found.");
            string apktool = Tools.JarPath(Tools.Apktool) ?? throw new InvalidOperationException("Apktool was not found.");
            string signer = Tools.JarPath(Tools.Signer) ?? throw new InvalidOperationException("uber-apk-signer was not found.");

            if (Directory.Exists(WorkDir)) Directory.Delete(WorkDir, true);
            Directory.CreateDirectory(WorkDir);
            Directory.CreateDirectory(OutputDir);
            string src = Path.Combine(WorkDir, "ifruit");

            log("Unpacking the APK (apktool)...");
            Java(java, apktool, "d -f -o " + Tools.Quote(src) + " " + Tools.Quote(apk), log, cancel);

            log("Applying the patches...");
            foreach (var p in TextPatches)
            {
                string path = Path.Combine(src, p.File.Replace('/', Path.DirectorySeparatorChar));
                string text = File.ReadAllText(path, new UTF8Encoding(false));
                string nl = text.Contains("\r\n") ? "\r\n" : "\n";
                string o = p.Old.Replace("\n", nl), n = p.New.Replace("\n", nl);
                int count = Count(text, o);
                if (count != 1) throw new InvalidOperationException("patch anchor found " + count + " times in " + p.File);
                File.WriteAllText(path, text.Replace(o, n), new UTF8Encoding(false));
            }
            string own = Path.Combine(src, "smali", "com", "ifruitrevival");
            Directory.CreateDirectory(own);
            foreach (var name in OwnSmali)
                File.WriteAllBytes(Path.Combine(own, name), Resource("smali/" + name));

            string lib = Path.Combine(src, NativePatches.LibPath.Replace('/', Path.DirectorySeparatorChar));
            byte[] so = File.ReadAllBytes(lib);
            string platformKey = NativePatches.PlatformKey(so);
            NativePatches.Apply(so, m => log("  " + m));
            File.WriteAllBytes(lib, so);

            log("Rebuilding the APK (apktool)...");
            string unsigned = Path.Combine(WorkDir, "ifruit-unsigned.apk");
            Java(java, apktool, "b -o " + Tools.Quote(unsigned) + " " + Tools.Quote(src), log, cancel);

            EnsureKeystore(log);
            log("Signing...");
            string signedDir = Path.Combine(WorkDir, "signed");
            Java(java, signer, "-a " + Tools.Quote(unsigned) + " -o " + Tools.Quote(signedDir) + " --ks " + Tools.Quote(Keystore) +
                 " --ksAlias " + KeyAlias + " --ksPass " + KeyPass + " --ksKeyPass " + KeyPass, log, cancel);
            var produced = Directory.GetFiles(signedDir, "*.apk");
            if (produced.Length != 1) throw new InvalidOperationException("The signed APK was not found.");

            File.Copy(produced[0], Path.Combine(OutputDir, ApkName), true);
            log("Copying the OBB files...");
            File.Copy(mainObb, Path.Combine(OutputDir, MainObbName), true);
            File.Copy(patchObb, Path.Combine(OutputDir, PatchObbName), true);
            File.WriteAllText(Path.Combine(Base, PlatformKeyFile), platformKey + "\n", Encoding.ASCII);
            try { Directory.Delete(WorkDir, true); } catch { }
            log("Done: " + Path.Combine(OutputDir, ApkName));
        }

        /// <summary>Writes ifruit-platform-key.txt from the original APK only (no build). Returns the key.</summary>
        public static string ExtractPlatformKey(string apk)
        {
            using (var z = ZipFile.OpenRead(apk))
            using (var s = z.GetEntry(NativePatches.LibPath).Open())
            using (var m = new MemoryStream())
            {
                s.CopyTo(m);
                string key = NativePatches.PlatformKey(m.ToArray());
                File.WriteAllText(Path.Combine(Base, PlatformKeyFile), key + "\n", Encoding.ASCII);
                return key;
            }
        }

        public static bool Built => File.Exists(Path.Combine(OutputDir, ApkName)) &&
                                    File.Exists(Path.Combine(OutputDir, MainObbName)) &&
                                    File.Exists(Path.Combine(OutputDir, PatchObbName));

        static void EnsureKeystore(Action<string> log)
        {
            if (File.Exists(Keystore)) return;
            string keytool = Tools.KeytoolExe() ?? throw new InvalidOperationException("keytool (part of Java) was not found.");
            log("Creating the signing key (" + Path.GetFileName(Keystore) + "): keep this file to install updates over this build.");
            var r = Tools.Run(keytool, "-genkeypair -keystore " + Tools.Quote(Keystore) + " -alias " + KeyAlias +
                              " -keyalg RSA -keysize 2048 -validity 10000 -storepass " + KeyPass + " -keypass " + KeyPass +
                              " -dname \"CN=iFruit Revival, OU=Local, O=Local, C=BR\"", log);
            if (r.Code != 0) throw new InvalidOperationException("keytool failed.");
        }

        static void Java(string java, string jar, string args, Action<string> log, CancellationToken cancel)
        {
            var r = Tools.Run(java, "-jar " + Tools.Quote(jar) + " " + args, log, cancel);
            if (r.Code != 0) throw new InvalidOperationException(Path.GetFileName(jar) + " failed (exit code " + r.Code + ").");
        }

        static int Count(string text, string part)
        {
            int n = 0, i = 0;
            while ((i = text.IndexOf(part, i, StringComparison.Ordinal)) >= 0) { n++; i += part.Length; }
            return n;
        }

        static byte[] Resource(string name)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var m = new MemoryStream())
            {
                if (s == null) throw new InvalidOperationException("missing resource " + name);
                s.CopyTo(m);
                return m.ToArray();
            }
        }
    }
}
