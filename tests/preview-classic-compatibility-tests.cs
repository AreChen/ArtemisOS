using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using ArtemisOS.Frontend;

internal static class PreviewClassicCompatibilityTests
{
    [STAThread]
    private static int Main(string[] args)
    {
        try {
            string root = Directory.CreateDirectory(args[0]).FullName;
            Check(PreviewRuntime.MatchesInstance("qemu.exe -android-ports 5584,5585 -m 4096", 5584, true), "Classic port pair rejected");
            Check(PreviewRuntime.MatchesInstance("qemu.exe \"-port\" \"5584\" -avd x", 5584, true), "Quoted port rejected");
            Check(!PreviewRuntime.MatchesInstance("qemu.exe -android-ports 5584,5587", 5584, true), "Wrong ADB port accepted");
            Check(!PreviewRuntime.MatchesInstance("qemu.exe -port 55840", 5584, true), "Port prefix accepted");
            Check(PreviewRuntime.MatchesInstance("qemu.exe -device avdstart,serial_number=5584,adb_port=5585,foo=1", 5584, false), "Next-gen identity regressed");
            string avd = Directory.CreateDirectory(Path.Combine(root, "avd")).FullName;
            Check(PreviewRuntime.ClassicDataPath(avd).EndsWith("userdata.img"), "Fresh data family differs from next-gen");
            File.WriteAllText(Path.Combine(avd, "userdata.img"), "base");
            File.WriteAllText(Path.Combine(avd, "userdata.img.qcow2"), "overlay");
            Check(PreviewRuntime.ClassicDataPath(avd).EndsWith("userdata.img"), "Next-gen data not selected");
            File.WriteAllText(Path.Combine(avd, "userdata-qemu.img.qcow2"), "overlay");
            bool rejected = false;
            try { PreviewRuntime.ClassicDataPath(avd); } catch (IOException) { rejected = true; }
            Check(rejected, "Ambiguous data families accepted");
            File.WriteAllText(Path.Combine(avd, "qemu-version.txt"), "10");
            rejected = false;
            try { PreviewRuntime.ClassicDataPath(avd); } catch (IOException error) { rejected = error.Message.Contains("新一代"); }
            Check(rejected, "Next-gen AVD downgrade did not stop before launching a classic engine");
            var candidate = PreviewGraphics.ForClassic(PreviewGraphics.GetCandidates("vulkan", ""))[0];
            Check(candidate.Mode == "swiftshader" && candidate.Environment["ANGLE_DEFAULT_PLATFORM"] == "vulkan", "Hardware ANGLE profile mismatch");
            string log = Path.Combine(root, "graphics.log");
            File.WriteAllText(log, "INFO | Graphics Adapter Android Emulator OpenGL ES Translator (NVIDIA RTX)\nINFO | Graphics API Version OpenGL ES 3.0\n");
            rejected = false;
            try { PreviewGraphics.ParseClassicGraphics(candidate, log); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Stock host OpenGL mislabeled as Vulkan");
            File.WriteAllText(log, "INFO | Graphics Adapter Android Emulator OpenGL ES Translator (ANGLE (NVIDIA, Vulkan 1.4 (NVIDIA RTX), driver))\nINFO | Graphics API Version OpenGL ES 3.0\n");
            Check(PreviewGraphics.ParseClassicGraphics(candidate, log).Contains("ANGLE"), "ANGLE Vulkan rejected");
            Application.EnableVisualStyles();
            var options = new FrontendOptions { Root = root, Preview = true, PreviewNative = true, Port = 5584 };
            using (var form = new ShellForm(options)) {
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var message = "Windows 虚拟 CPU 执行异常。\nWHPX: Unexpected VP exit code 4\n启动日志：D:\\" + new string('x', 180) + ".stdout.log\nD:\\" + new string('y', 180) + ".stderr.log";
                typeof(ShellForm).GetField("failure", flags).SetValue(form, message);
                form.ClientSize = new Size(420, 640);
                typeof(ShellForm).GetMethod("UpdateLayout", flags).Invoke(form, null);
                var details = (TextBox)typeof(ShellForm).GetField("failureDetails", flags).GetValue(form);
                var button = (Control)typeof(ShellForm).GetField("reconnect", flags).GetValue(form);
                Check(details.Multiline && details.ReadOnly && details.ScrollBars == ScrollBars.Vertical && details.Text.Contains(new string('y', 180)), "Error text clipped or not scrollable");
                Check(details.Top > 0 && details.Bottom <= button.Top && form.ClientRectangle.Contains(details.Bounds), "Error content overlaps action or leaves window");
                using (var bitmap = new Bitmap(form.Width, form.Height)) {
                    form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(root, "error-details.png"));
                }
            }
            Console.WriteLine("PASS: classic/next-gen identity isolation, explicit userdata selection, ambiguous data rejection, truthful Vulkan detection and complete scrollable error details.");
            return 0;
        } catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
