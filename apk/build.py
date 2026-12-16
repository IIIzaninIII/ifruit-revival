"""Build the patched iFruit APK for iFruit Revival (option A in docs/apk-analysis.md).

Inputs (in binaries/, never committed):
  ifruit-1-11-44-3-google.apk            original 1.11.44.3 APK
  main.98.com.rockstargames.ifruit.obb   main OBB from 1.10.40.4 (same size as main.145)
  patch.143.com.rockstargames.ifruit.obb 192-byte placeholder patch OBB

Outputs (in binaries/out/):
  ifruit-revival.apk                patched, zipaligned, signed with our own key
  main.145.com.rockstargames.ifruit.obb  copy of main.98 under the name 1.11.44.3 expects
  patch.145.com.rockstargames.ifruit.obb copy of the placeholder patch
  ifruit-platform-key.txt           the app's request-body key, read from YOUR copy of the APK; the PC
                                    program needs it next to IFruitRevival.exe to read encrypted requests
                                    (copied there automatically when external/bin/Release/net48 exists).
                                    Rockstar's data: never commit it.

Tools: Java, apktool.jar and uber-apk-signer.jar (paths below or via env vars).
Usage: python apk/build.py
"""
import base64
import hashlib
import os
import shutil
import subprocess
import sys
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BIN = os.path.join(ROOT, "binaries")
OUT = os.path.join(BIN, "out")
WORK = os.path.join(BIN, "build", "ifruit")
TOOLS = os.path.join(os.path.expanduser("~"), "tools")
APKTOOL = os.environ.get("APKTOOL_JAR", os.path.join(TOOLS, "apktool.jar"))
SIGNER = os.environ.get("UBER_SIGNER_JAR", os.path.join(TOOLS, "uber-apk-signer.jar"))
KEYSTORE = os.path.join(BIN, "ifruit-revival.keystore")  # created on first run; keep it to allow updates
# The key was created when the project was called Chop Revival: same file (renamed), same alias and
# password, so the phone accepts the new APK as an update.
if not os.path.exists(KEYSTORE) and os.path.exists(os.path.join(BIN, "chop-revival.keystore")):
    os.rename(os.path.join(BIN, "chop-revival.keystore"), KEYSTORE)
KEY_ALIAS = "choprevival"
KEY_PASS = "choprevival"  # local debug key only

SRC_APK = os.path.join(BIN, "ifruit-1-11-44-3-google.apk")
SRC_APK_SHA256 = "14a114acb81b11c33c737ac13f6e327223a39d4ac394120cdce78c06bae345a0"
MAIN_OBB = os.path.join(BIN, "main.98.com.rockstargames.ifruit.obb")
MAIN_OBB_SIZE = 131418876
PATCH_OBB = os.path.join(BIN, "patch.143.com.rockstargames.ifruit.obb")
PATCH_OBB_SIZE = 192

REDIRECT = "    invoke-static {p1}, Lcom/ifruitrevival/Redirect;->rewrite(Ljava/lang/String;)Ljava/lang/String;\n\n    move-result-object p1\n"
LOG_BODY = "    invoke-static {p1}, Lcom/ifruitrevival/Redirect;->log(Ljava/lang/String;)V\n\n    return-void\n"
LOG_BODY_STATIC = "    invoke-static {p0}, Lcom/ifruitrevival/Redirect;->log(Ljava/lang/String;)V\n\n    return-void\n"

# (file relative to the apktool output, exact old text, new text). Each old text must occur once.
PATCHES = [
    # 1. Redirect every request made through the Java HTTP layer.
    ("smali/com/rockstargames/hal/andHttp.smali",
     ".method public static AsyncGET(ILjava/lang/String;Ljava/lang/String;)V\n    .locals 4\n",
     ".method public static AsyncGET(ILjava/lang/String;Ljava/lang/String;)V\n    .locals 4\n\n" + REDIRECT),
    ("smali/com/rockstargames/hal/andHttp.smali",
     ".method public static GET(ILjava/lang/String;Ljava/lang/String;)V\n    .locals 4\n",
     ".method public static GET(ILjava/lang/String;Ljava/lang/String;)V\n    .locals 4\n\n" + REDIRECT),
    ("smali/com/rockstargames/hal/andHttp.smali",
     ".method public static HEAD(ILjava/lang/String;)V\n    .locals 2\n",
     ".method public static HEAD(ILjava/lang/String;)V\n    .locals 2\n\n" + REDIRECT),
    ("smali/com/rockstargames/hal/andHttp.smali",
     ".method public static POST(ILjava/lang/String;Ljava/lang/String;[B)V\n    .locals 5\n",
     ".method public static POST(ILjava/lang/String;Ljava/lang/String;[B)V\n    .locals 5\n\n" + REDIRECT),
    # 2. Turn the empty HTTP / presence log stubs into logcat output (tag IFruitRevival).
    ("smali/com/rockstargames/hal/andHttp.smali",
     ".method public static log(Ljava/lang/String;)V\n    .locals 0\n\n    return-void\n",
     ".method public static log(Ljava/lang/String;)V\n    .locals 0\n\n" + LOG_BODY_STATIC),
    ("smali/com/rockstargames/hal/PresenceConnection.smali",
     ".method private pLog(Ljava/lang/String;)V\n    .locals 0\n\n    return-void\n",
     ".method private pLog(Ljava/lang/String;)V\n    .locals 0\n\n" + LOG_BODY),
    # 3. Accept the 192-byte placeholder patch OBB instead of the 170282-byte patch.145.
    ("smali/com/rockstargames/hal/andFile.smali",
     "    const-wide/32 v11, 0x2992a\n",
     "    const-wide/16 v11, 0xc0\n"),
    # 4. Do not block start-up on WRITE_EXTERNAL_STORAGE (reading our own OBB dir needs no permission).
    ("smali/com/rockstargames/ifruit/StartupActivity.smali",
     "invoke-static {p0, p1}, Landroid/support/v4/content/ContextCompat;->checkSelfPermission(Landroid/content/Context;Ljava/lang/String;)I\n\n    move-result v0\n",
     "invoke-static {p0, p1}, Landroid/support/v4/content/ContextCompat;->checkSelfPermission(Landroid/content/Context;Ljava/lang/String;)I\n\n    move-result v0\n\n    const/4 v0, 0x0\n"),
    # 5. Manifest: cleartext HTTP, run-as, disable heap pointer tagging (Android 12+
    #    MTE/TBI breaks this 2019 .so's refcounted views → Scudo abort on login).
    ("AndroidManifest.xml",
     '<application android:allowBackup="true"',
     '<application android:usesCleartextTraffic="true" android:debuggable="true" '
     'android:allowNativeHeapPointerTagging="false" android:allowBackup="true"'),
    # 6. Auto-sized labels measured their width from the glyph ink bounds (getTextBounds), which on
    #    current Android is narrower than the advance width the TextView draws: the last letter was
    #    cut ("PESO" showed as "PESC"). Measure the advance width instead, plus a small margin.
    ("smali/com/rockstargames/hal/andLabel.smali",
     "    invoke-virtual {v4}, Landroid/graphics/Rect;->width()I\n\n    move-result v5\n\n    add-int/lit8 v5, v5, 0x2\n",
     "    invoke-virtual {v2, v5}, Landroid/graphics/Paint;->measureText(Ljava/lang/String;)F\n\n"
     "    move-result v5\n\n    float-to-int v5, v5\n\n    add-int/lit8 v5, v5, 0x4\n"),
    # 7. Let the main screen use the area beside the camera cut-out (Android 9+). Without it the
    #    landscape Chop game gets a black bar on one side and its top row is cut.
    ("AndroidManifest.xml",
     'android:name="com.rockstargames.ifruit.MainActivity" android:resizeableActivity="false" '
     'android:screenOrientation="sensorPortrait" android:theme="@android:style/Theme.NoTitleBar.Fullscreen"',
     'android:name="com.rockstargames.ifruit.MainActivity" android:resizeableActivity="false" '
     'android:screenOrientation="sensorPortrait" android:theme="@style/RevivalFullscreen"'),
    ("res/values/styles.xml",
     "</resources>",
     '    <style name="RevivalFullscreen" parent="@android:style/Theme.NoTitleBar.Fullscreen" />\n</resources>'),
    ("res/values-v28/styles.xml",
     "</resources>",
     '    <style name="RevivalFullscreen" parent="@android:style/Theme.NoTitleBar.Fullscreen">\n'
     '        <item name="android:windowLayoutInDisplayCutoutMode">shortEdges</item>\n'
     '    </style>\n</resources>'),
    # 8. Fixed-width labels: narrow the letters of a one-line text that is a little too wide
    #    (LabelFit.smali), and redraw the label's cached bitmap when that changes.
    ("smali/com/rockstargames/hal/andLabel$andLabelImpl.smali",
     '.method protected onDraw(Landroid/graphics/Canvas;)V\n    .locals 12\n\n',
     '.method protected onDraw(Landroid/graphics/Canvas;)V\n    .locals 12\n\n'
     '    invoke-static {p0}, Lcom/ifruitrevival/LabelFit;->fit(Landroid/widget/TextView;)Z\n\n'
     '    move-result v0\n\n    if-eqz v0, :revival_fit_done\n\n    const/4 v0, 0x1\n\n'
     '    iput-boolean v0, p0, Lcom/rockstargames/hal/andLabel$andLabelImpl;->dirtyFlag:Z\n\n'
     '    :revival_fit_done\n'),
]


def run(cmd):
    print("> " + " ".join(cmd))
    subprocess.run(cmd, check=True)


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def check_inputs():
    for p in (APKTOOL, SIGNER, SRC_APK, MAIN_OBB, PATCH_OBB):
        if not os.path.isfile(p):
            sys.exit("missing: " + p)
    if sha256(SRC_APK) != SRC_APK_SHA256:
        sys.exit("unexpected SHA-256 for " + SRC_APK)
    if os.path.getsize(MAIN_OBB) != MAIN_OBB_SIZE:
        sys.exit("main OBB must be %d bytes" % MAIN_OBB_SIZE)
    if os.path.getsize(PATCH_OBB) != PATCH_OBB_SIZE:
        sys.exit("patch OBB must be %d bytes" % PATCH_OBB_SIZE)


def apply_patches():
    for rel, old, new in PATCHES:
        path = os.path.join(WORK, rel)
        with open(path, encoding="utf-8", newline="") as f:
            text = f.read()
        nl = "\r\n" if "\r\n" in text else "\n"
        o, n = old.replace("\n", nl), new.replace("\n", nl)
        count = text.count(o)
        if count != 1:
            sys.exit("patch anchor found %d times in %s:\n%s" % (count, rel, old))
        with open(path, "w", encoding="utf-8", newline="") as f:
            f.write(text.replace(o, n))
        print("patched " + rel)
    dst = os.path.join(WORK, "smali", "com", "ifruitrevival")
    os.makedirs(dst, exist_ok=True)
    for name in ("Redirect.smali", "LabelFit.smali"):
        shutil.copy(os.path.join(ROOT, "apk", "smali", "com", "ifruitrevival", name), dst)
        print("added smali/com/ifruitrevival/" + name)

    # Native: soften Release→destroy (Scudo double-free on login text fields).
    so = os.path.join(WORK, "lib", "arm64-v8a", "libifruit.so")
    run([sys.executable, os.path.join(ROOT, "apk", "patch_libifruit.py"), so])


# Base64 "platform key" inside libifruit.so: [version 11][32 RC4 key][16 XOR key][16 hash key].
# The app encrypts game-service request bodies with it (see shared/RosEmulator.cs, DecryptBody).
PLATFORM_KEY_OFFSET = 0x4bf7d1
PLATFORM_KEY_NAME = "ifruit-platform-key.txt"
PROGRAM_DIR = os.path.join(ROOT, "external", "bin", "Release", "net48")


def extract_platform_key():
    with zipfile.ZipFile(SRC_APK) as z:
        so = z.read("lib/arm64-v8a/libifruit.so")
    end = so.index(b"\0", PLATFORM_KEY_OFFSET)
    text = so[PLATFORM_KEY_OFFSET:end]
    key = base64.b64decode(text)
    if len(key) != 65 or key[0] != 11:
        sys.exit("platform key not found at 0x%x" % PLATFORM_KEY_OFFSET)
    targets = [os.path.join(OUT, PLATFORM_KEY_NAME)]
    if os.path.isdir(PROGRAM_DIR):
        targets.append(os.path.join(PROGRAM_DIR, PLATFORM_KEY_NAME))
    for t in targets:
        with open(t, "w", encoding="ascii") as f:
            f.write(text.decode("ascii") + "\n")
        print("wrote " + t)


def ensure_keystore():
    if os.path.isfile(KEYSTORE):
        return
    keytool = shutil.which("keytool") or os.path.join(os.path.dirname(shutil.which("java") or ""), "keytool")
    java_home = os.environ.get("JAVA_HOME")
    if java_home and not os.path.isfile(keytool) and not shutil.which("keytool"):
        keytool = os.path.join(java_home, "bin", "keytool")
    run([keytool, "-genkeypair", "-keystore", KEYSTORE, "-alias", KEY_ALIAS, "-keyalg", "RSA",
         "-keysize", "2048", "-validity", "10000", "-storepass", KEY_PASS, "-keypass", KEY_PASS,
         "-dname", "CN=iFruit Revival, OU=Local, O=Local, C=BR"])


def main():
    check_inputs()
    if os.path.isdir(WORK):
        shutil.rmtree(WORK)
    os.makedirs(OUT, exist_ok=True)
    run(["java", "-jar", APKTOOL, "d", "-f", "-o", WORK, SRC_APK])
    apply_patches()
    unsigned = os.path.join(BIN, "build", "ifruit-unsigned.apk")
    run(["java", "-jar", APKTOOL, "b", "-o", unsigned, WORK])
    ensure_keystore()
    signed_dir = os.path.join(BIN, "build", "signed")
    if os.path.isdir(signed_dir):
        shutil.rmtree(signed_dir)
    run(["java", "-jar", SIGNER, "-a", unsigned, "-o", signed_dir, "--ks", KEYSTORE,
         "--ksAlias", KEY_ALIAS, "--ksPass", KEY_PASS, "--ksKeyPass", KEY_PASS])
    produced = [f for f in os.listdir(signed_dir) if f.endswith(".apk")]
    if len(produced) != 1:
        sys.exit("signer output not found in " + signed_dir)
    final = os.path.join(OUT, "ifruit-revival.apk")
    shutil.copy(os.path.join(signed_dir, produced[0]), final)
    shutil.copy(MAIN_OBB, os.path.join(OUT, "main.145.com.rockstargames.ifruit.obb"))
    shutil.copy(PATCH_OBB, os.path.join(OUT, "patch.145.com.rockstargames.ifruit.obb"))
    extract_platform_key()
    print("\nDone:\n  " + final + "\n  OBBs in " + OUT)


if __name__ == "__main__":
    if sys.argv[1:] == ["--key-only"]:  # just (re)write the platform key, no APK build
        if not os.path.isfile(SRC_APK) or sha256(SRC_APK) != SRC_APK_SHA256:
            sys.exit("missing or unexpected: " + SRC_APK)
        os.makedirs(OUT, exist_ok=True)
        extract_platform_key()
    else:
        main()
