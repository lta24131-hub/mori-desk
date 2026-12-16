using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QingJie;

// Drive the real capture controls without ever showing a desktop window.
internal static class SnapshotTest {
    const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    static T Field<T>(object owner, string name) {
        return (T)owner.GetType().GetField(name, Private).GetValue(owner);
    }
    static void Check(bool condition, string message) {
        if (!condition) throw new InvalidOperationException(message);
    }
    static void RequireHidden(Window window) {
        Check(!window.IsVisible && new WindowInteropHelper(window).Handle == IntPtr.Zero, "Expected an offscreen window.");
    }
    static byte[] Pixels(BitmapSource source) {
        int stride = checked(source.PixelWidth * 4);
        var bytes = new byte[checked(stride * source.PixelHeight)];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(bytes, stride, 0);
        return bytes;
    }
    static BitmapSource Input(string path) {
        if (path != null) {
            using (var stream = File.OpenRead(path)) {
                var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                // Keep the selection exactly one DIP per source pixel regardless of PNG metadata.
                var image = BitmapSource.Create(frame.PixelWidth, frame.PixelHeight, 96, 96, PixelFormats.Bgra32,
                    null, Pixels(frame), frame.PixelWidth * 4);
                image.Freeze();
                return image;
            }
        }
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 840, 100));
            dc.DrawText(new FormattedText("The children are reading a book in the garden.",
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 30, Brushes.Black, 1),
                new Point(26, 28));
        }
        var result = new RenderTargetBitmap(840, 100, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }

    static int width, height, words, reads, calls, chineseCharacters, unplaced;
    static string selectedProvider, rejectedProvider;
    static bool pixelsChanged, toggled, fullText;
    static readonly Stopwatch total = new Stopwatch(), recognition = new Stopwatch(), translation = new Stopwatch();
    static async Task Exercise(string output, string path) {
        var image = Input(path);
        width = image.PixelWidth;
        height = image.PixelHeight;
        var snapshot = new Snapshot { Image = image, Bounds = new System.Drawing.Rectangle(0, 0, width, height) };
        var editor = new CaptureWindow(snapshot, null, new CaptureFeatures { SmartSelection = false });
        TextWindow reader = null;
        try {
            RequireHidden(editor);
            var surface = Field<ScreenshotSurface>(editor, "surface");
            var area = new Rect(0, 0, width, height);
            surface.Measure(area.Size);
            surface.Arrange(area);
            surface.Selection = area;
            var original = Pixels(surface.Export());
            var ocr = editor.ReadCaptureOcr;
            editor.ReadCaptureOcr = async (source, token) => {
                reads++;
                recognition.Start();
                try {
                    var page = await ocr(source, token);
                    words = page.Words.Count;
                    return page;
                } finally { recognition.Stop(); }
            };
            var send = editor.TranslateCaptureText;
            editor.TranslateCaptureText = async (input, token, target, provider) => {
                // Never forward a capture to a non-bundled provider, including retries.
                if (provider != "local") {
                    rejectedProvider = provider ?? "(null)";
                    throw new InvalidOperationException("Blocked a non-local provider.");
                }
                calls++;
                translation.Start();
                try { return await send(input, token, target, provider); }
                finally { translation.Stop(); }
            };
            editor.PresentTextViewer = viewer => reader = viewer;
            var button = Field<Button>(editor, "translateButton");
            Action click = () => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            total.Start();
            click();
            while (Field<CancellationTokenSource>(editor, "translationCancel") != null) {
                if (total.ElapsedMilliseconds > 240000) throw new TimeoutException("Capture timed out.");
                await Task.Delay(20);
            }
            total.Stop();
            RequireHidden(editor);
            selectedProvider = Field<string>(editor, "imageTranslationProvider");
            Check(rejectedProvider == null, "Blocked a non-local provider.");
            Check(reads == 1 && words > 0, "OCR did not recognize any words.");
            Check(calls > 0 && selectedProvider == "local", "No completed local translation.");
            Check(surface.ShowTranslation && surface.TranslationImage != null, "Missing translated image.");
            var result = Field<ImageTranslationResult>(editor, "imageTranslationResult");
            chineseCharacters = result.Transcript.Count(c => c >= '\u3400' && c <= '\u9fff');
            unplaced = result.UnplacedCount;
            Check(chineseCharacters > 0, "The transcript contains no Chinese characters.");
            var translated = surface.Export();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(translated));
            using (var stream = File.Create(Path.Combine(output, "translated.png"))) encoder.Save(stream);
            var translatedPixels = Pixels(translated);
            pixelsChanged = !original.SequenceEqual(translatedPixels);
            Check(pixelsChanged || (path != null && unplaced > 0), "Translation did not change the image.");
            int completedCalls = calls;
            click();
            Check(!surface.ShowTranslation && original.SequenceEqual(Pixels(surface.Export())), "Original image mismatch.");
            click();
            Check(surface.ShowTranslation && translatedPixels.SequenceEqual(Pixels(surface.Export())), "Translated image mismatch.");
            toggled = true;

            var link = Field<TextBlock>(editor, "translationStatus").Inlines.OfType<Hyperlink>()
                .Single(h => h.Inlines.OfType<Run>().Any(run => run.Text == "查看完整译文"));
            link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent, link));
            Check(reader != null, "Missing full translation viewer.");
            RequireHidden(reader);
            Check(ReferenceEquals(result, Field<ImageTranslationResult>(reader, "imageTranslation")) &&
                  Field<TextBox>(reader, "result").Text.Replace("\r\n", "\n") == result.Transcript.Replace("\r\n", "\n"),
                  "Viewer did not reuse the translated text.");
            Check(reads == 1 && calls == completedCalls && rejectedProvider == null, "Unexpected repeated request.");
            Check(AppState.Settings.TranslationProvider == "tencent", "Capture changed the global translation preference.");
            fullText = true;
        } finally {
            if (reader != null) reader.Close();
            if (!Field<bool>(editor, "closed")) editor.Close();
        }
    }

    [STAThread]
    static int Main(string[] args) {
        string output = args[0], error = null;
        try {
            string data = Directory.CreateDirectory(Path.Combine(output, "data")).FullName;
            string temp = Directory.CreateDirectory(Path.Combine(output, "temp")).FullName;
            Environment.SetEnvironmentVariable("MORI_DESK_DATA", data);
            Environment.SetEnvironmentVariable("TEMP", temp);
            Environment.SetEnvironmentVariable("TMP", temp);
            Environment.SetEnvironmentVariable("PYTHONNOUSERSITE", "1");
            Environment.SetEnvironmentVariable("HF_HUB_OFFLINE", "1");
            Run(data, output, args.Length > 1 ? args[1] : null);
        } catch (Exception ex) {
            error = ex.GetType().Name + ": " + ex.Message;
        }
        var report = new JavaScriptSerializer().Serialize(new {
            passed = error == null, error, width, height, reads, words, calls, selectedProvider, rejectedProvider,
            chineseCharacters, unplaced, pixelsChanged, toggled, fullText, ocrMs = recognition.ElapsedMilliseconds,
            translationMs = translation.ElapsedMilliseconds, clickToImageMs = total.ElapsedMilliseconds
        });
        File.WriteAllText(Path.Combine(output, "result.json"), report);
        Console.WriteLine(report);
        return error == null ? 0 : 1;
    }
    static void Run(string data, string output, string input) {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Preferences.TestFilePath = Path.Combine(data, "settings.json");
        OfflinePacks.TestFolder = Path.Combine(data, "packs");
        OcrLanguagePacks.TestFolder = Path.Combine(data, "languages");
        OcrLanguagePacks.TestSelection = "";
        AppState.Settings = new Preferences { TranslationProvider = "tencent" };
        Check(OcrWorker.UsesModernEngine(""), "Bundled OCR engine unavailable.");
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var frame = new DispatcherFrame();
        var task = Exercise(output, input);
        task.ContinueWith(t => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
        app.Shutdown();
    }
}
