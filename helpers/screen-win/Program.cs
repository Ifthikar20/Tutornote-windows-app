// tutornote-screen.exe: the Windows screen helper. The Windows twin of the Mac app's
// helpers/screen/main.swift, speaking the same JSON lines (src/main/screen.ts): one command per
// line on stdin ("cmd"), one answer or event per line on stdout ("ev"), its log on stderr. Built
// with the C# compiler that comes with Windows (.NET Framework 4.8): scripts/build-screen-helper.mjs.
//
// Points and boxes are physical screen pixels here; the app turns them into its own points
// (screen.ts). Window ids are window handles. Nothing it reads is written to its log: codes,
// counts and times only.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Tutornote.Screen
{
    public static class Out
    {
        static readonly object Gate = new object();
        static TextWriter writer;
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public static void Init()
        {
            writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        }

        public static void Send(Dictionary<string, object> message)
        {
            string line = Json.Serialize(message);
            lock (Gate) { writer.WriteLine(line); }
        }

        public static void Error(long id, string code)
        {
            Send(new Dictionary<string, object> { { "id", id }, { "ev", "error" }, { "code", code } });
        }

        public static void Log(string line)
        {
            lock (Gate) { Console.Error.WriteLine("[screen-win] " + line); }
        }

        public static Dictionary<string, object> Parse(string line)
        {
            return Json.Deserialize<Dictionary<string, object>>(line);
        }
    }

    public static class J
    {
        public static double Num(Dictionary<string, object> m, string key, double fallback)
        {
            object v;
            if (m == null || !m.TryGetValue(key, out v) || v == null) return fallback;
            try { return Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); } catch (Exception) { return fallback; }
        }

        public static bool Has(Dictionary<string, object> m, string key) { object v; return m.TryGetValue(key, out v) && v != null; }

        public static string Str(Dictionary<string, object> m, string key)
        {
            object v;
            return m.TryGetValue(key, out v) && v is string ? (string)v : "";
        }

        public static bool Bool(Dictionary<string, object> m, string key)
        {
            object v;
            return m.TryGetValue(key, out v) && v is bool && (bool)v;
        }

        public static List<double> Nums(Dictionary<string, object> m, string key)
        {
            var list = new List<double>();
            object v;
            if (!m.TryGetValue(key, out v) || !(v is IEnumerable) || v is string) return list;
            foreach (object o in (IEnumerable)v)
                try { list.Add(Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture)); } catch (Exception) { }
            return list;
        }

        public static List<string> Strs(Dictionary<string, object> m, string key)
        {
            var list = new List<string>();
            object v;
            if (!m.TryGetValue(key, out v) || !(v is IEnumerable) || v is string) return list;
            foreach (object o in (IEnumerable)v) if (o is string) list.Add((string)o);
            return list;
        }

        public static double R(double v) { return Math.Round(v, 1); }

        public static Dictionary<string, object> Frame(RECT r)
        {
            return new Dictionary<string, object> { { "x", r.Left }, { "y", r.Top }, { "w", r.Width }, { "h", r.Height } };
        }
    }

    public static class Program
    {
        public static uint ParentPid;
        public static readonly long StartUnixMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;

        [STAThread]
        public static int Main(string[] args)
        {
            if (Array.IndexOf(args, "--selftest") >= 0) return SelfTest.Run();
            try { Win32.SetProcessDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); } catch (EntryPointNotFoundException) { }
            Out.Init();

            string parentExe;
            ParentPid = Win32.ParentOf((uint)System.Diagnostics.Process.GetCurrentProcess().Id, out parentExe);
            string parent = Path.GetFileName(parentExe).ToLowerInvariant();
            bool devCopy = !AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\').EndsWith("resources", StringComparison.OrdinalIgnoreCase);
            if (parent != "tutornote.exe" && parent != "electron.exe" && !(devCopy && Array.IndexOf(args, "--any-parent") >= 0))
            {
                Out.Log("refused: started by " + (parent.Length > 0 ? parent : "an unknown program") + ", not Tutornote");
                return 1;
            }
            Out.Log("started (ocr " + (Ocr.Language.Length > 0 ? Ocr.Language : "none") + ")");

            Input.Start();
            Watcher.Start();

            var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            string line;
            while ((line = stdin.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.Length == 0) continue;
                Dictionary<string, object> cmd;
                try { cmd = Out.Parse(line); } catch (Exception) { Out.Log("a command that is not JSON"); continue; }
                try { Dispatch(cmd); } catch (Exception e) { Out.Log("command failed: " + e.GetType().Name); }
            }
            Out.Log("stdin closed: exiting");
            Environment.Exit(0);
            return 0;
        }

        static void Dispatch(Dictionary<string, object> cmd)
        {
            string name = J.Str(cmd, "cmd");
            long id = (long)J.Num(cmd, "id", -1);
            switch (name)
            {
                // Windows asks no permission of a desktop app to read the screen or post a page turn.
                case "status":
                case "request":
                    Out.Send(new Dictionary<string, object> { { "ev", "status" }, { "screen", true } });
                    break;
                case "ax":
                    Out.Send(new Dictionary<string, object> { { "ev", "ax" }, { "trusted", true } });
                    break;
                case "read":
                    ThreadPool.QueueUserWorkItem(delegate { Reader.Read(cmd, id); });
                    break;
                case "turn":
                    ThreadPool.QueueUserWorkItem(delegate { Turner.Turn(cmd, id); });
                    break;
                case "cancel":
                    Turner.Cancel(id);
                    break;
                case "watch":
                    Watcher.Watch(new IntPtr((long)J.Num(cmd, "window", 0)));
                    break;
                case "unwatch":
                    Watcher.Watch(IntPtr.Zero);
                    break;
                case "companion":
                    Watcher.Companion(J.Bool(cmd, "on"), J.Nums(cmd, "stop"), J.Strs(cmd, "private"), J.Strs(cmd, "readers"));
                    break;
                case "observe":
                    Watcher.Observe(J.Nums(cmd, "windows"), J.Nums(cmd, "page"));
                    break;
                case "front":
                    BringForward(new IntPtr((long)J.Num(cmd, "window", 0)));
                    break;
                case "noactivate":
                    NoActivate(new IntPtr((long)J.Num(cmd, "window", 0)));
                    break;
                case "cursor":
                    Watcher.Cursor(J.Bool(cmd, "on"));
                    break;
                case "crop":
                    ThreadPool.QueueUserWorkItem(delegate { Crop(cmd, id); });
                    break;
                case "chord":
                    // Control+Option has no Windows twin (Ctrl+Alt is AltGr on many keyboards): no chord yet.
                    if (J.Bool(cmd, "on"))
                        Out.Send(new Dictionary<string, object> { { "ev", "chord" }, { "kind", "state" }, { "on", false }, { "why", "hidden" } });
                    break;
                default:
                    if (id >= 0) Out.Error(id, "bad_command");
                    Out.Log("unknown command");
                    break;
            }
        }

        /** A crop's longer side at the most, and its JPEG quality. */
        const int CROP_MAX = 1024;
        const long CROP_QUALITY = 82;

        /**
         * A circled picture (circle to explain): {window, x, y, w, h} in physical pixels, answered
         * {id, ev: "crop", data (JPEG, base64), w, h, type}. It is cut from the window's own picture, as
         * a read takes it (Capture.Window), so a window lying over the ring (a password manager's
         * pop-up, a message) is never in it, nor Tutornote's own (the ring's ink, the tutor). Only the
         * part of the rectangle inside the window, scaled so its longer side is CROP_MAX at the most.
         * Nothing of a private window ("private"), nor while Windows' own secure desktop has the screen,
         * nor for under 8 pixels a side. A window that gives no picture of its own is pictured from the
         * screen as it shows, and refused ("private") when a private window lies over the rectangle.
         * With no `window` (an app older than this) it is the screen as it shows.
         */
        static void Crop(Dictionary<string, object> cmd, long id)
        {
            try
            {
                int x = (int)Math.Round(J.Num(cmd, "x", 0)), y = (int)Math.Round(J.Num(cmd, "y", 0));
                int w = (int)Math.Round(J.Num(cmd, "w", 0)), h = (int)Math.Round(J.Num(cmd, "h", 0));
                if (w < 8 || h < 8 || w > 16384 || h > 16384) { Out.Error(id, "bad_rect"); return; }
                if (Windows.SecureDesktop()) { Out.Error(id, "secure"); return; }
                var rect = new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
                Picture cut = null;
                if (J.Has(cmd, "window"))
                {
                    IntPtr win = new IntPtr((long)J.Num(cmd, "window", 0));
                    if (!Win32.IsWindow(win) || !Windows.OnScreen(win)) { Out.Error(id, "window_gone"); return; }
                    if (Watcher.PointReadPrivate(win)) { Out.Error(id, "private"); return; }
                    RECT frame = Win32.FrameOf(win);
                    rect = Windows.Shared(rect, frame);
                    w = rect.Width; h = rect.Height;
                    if (w < 8 || h < 8) { Out.Error(id, "bad_rect"); return; }
                    bool fromScreen;
                    Picture whole = Capture.Window(win, frame, out fromScreen);
                    if (whole == null) { Out.Error(id, "capture_failed"); return; }
                    if (fromScreen && Watcher.PrivateInFront(win, rect)) { Out.Error(id, "private"); return; }
                    cut = Capture.Crop(whole, rect.Left - frame.Left, rect.Top - frame.Top, w, h);
                    if (cut == null) { Out.Error(id, "capture_failed"); return; }
                    w = cut.W; h = cut.H;
                }
                double k = Math.Min(1.0, CROP_MAX / (double)Math.Max(w, h));
                int dw = Math.Max(1, (int)Math.Round(w * k)), dh = Math.Max(1, (int)Math.Round(h * k));
                Picture pic = cut != null ? Capture.Scaled(cut, dw, dh) : Capture.Screen(rect, dw, dh);
                if (pic == null) { Out.Error(id, "capture_failed"); return; }
                Out.Send(new Dictionary<string, object>
                {
                    { "id", id }, { "ev", "crop" }, { "data", Jpeg(pic, CROP_QUALITY) }, { "w", dw }, { "h", dh }, { "type", "image/jpeg" },
                });
            }
            catch (Exception e)
            {
                Out.Log("crop failed: " + e.GetType().Name);
                Out.Error(id, "capture_failed");
            }
        }

        /** A picture as a JPEG, base64. */
        public static string Jpeg(Picture pic, long quality)
        {
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pic.Bgra, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                using (var bmp = new System.Drawing.Bitmap(pic.W, pic.H, pic.W * 4, System.Drawing.Imaging.PixelFormat.Format32bppRgb, handle.AddrOfPinnedObject()))
                using (var ms = new MemoryStream())
                {
                    System.Drawing.Imaging.ImageCodecInfo jpeg = null;
                    foreach (var c in System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders()) if (c.MimeType == "image/jpeg") jpeg = c;
                    var ps = new System.Drawing.Imaging.EncoderParameters(1);
                    ps.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                    if (jpeg != null) bmp.Save(ms, jpeg, ps);
                    else bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Jpeg);
                    return Convert.ToBase64String(ms.ToArray());
                }
            }
            finally { handle.Free(); }
        }

        /**
         * One of Tutornote's own windows takes clicks without coming to the front (screenTeach.ts
         * stopTakingKeys, which says why Electron's own way will not do). Nobody else's window.
         */
        static void NoActivate(IntPtr h)
        {
            if (!Win32.IsWindow(h) || Win32.PidOf(h) != ParentPid) return;
            long style = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64();
            Win32.SetWindowLongPtr(h, Win32.GWL_EXSTYLE, new IntPtr(Win32.WithNoActivate(style)));
        }

        /**
         * A window read before, brought to the front: the board's "Back to {app}", and the keys given
         * back after a question typed to the tutor. Only while Tutornote has the front (it never takes
         * it from another app). Windows refuses a plain SetForegroundWindow from a background program,
         * so the helper joins the foreground thread (Tutornote's) for the hand-over, as Windows allows.
         */
        static void BringForward(IntPtr h)
        {
            if (!Win32.IsWindow(h)) return;
            IntPtr fg = Win32.GetForegroundWindow();
            uint fgPid;
            uint fgThread = Win32.GetWindowThreadProcessId(fg, out fgPid);
            if (fgPid != ParentPid) return;
            if (Win32.IsIconic(h)) Win32.ShowWindow(h, 9);
            uint me = Win32.GetCurrentThreadId();
            bool joined = fgThread != 0 && fgThread != me && Win32.AttachThreadInput(me, fgThread, true);
            try
            {
                Win32.BringWindowToTop(h);
                if (!Win32.SetForegroundWindow(h)) Out.Log("front: Windows kept the front where it was");
            }
            finally
            {
                if (joined) Win32.AttachThreadInput(me, fgThread, false);
            }
        }
    }

    public static class Reader
    {
        /** A window gone off screen for a moment (a desktop switch) is waited for this long. */
        const int SPACE_WAIT_MS = 1200;

        public static void Read(Dictionary<string, object> cmd, long id)
        {
            try
            {
                IntPtr h;
                long heldMs = 0;
                if (J.Has(cmd, "window"))
                {
                    h = new IntPtr((long)J.Num(cmd, "window", 0));
                    if (!Win32.IsWindow(h)) { Out.Error(id, "window_gone"); return; }
                    long until = Clock.Ms + SPACE_WAIT_MS, from = Clock.Ms;
                    while (!Windows.OnScreen(h) && Clock.Ms < until) Thread.Sleep(50);
                    if (!Windows.OnScreen(h)) { Out.Error(id, "window_gone"); return; }
                    heldMs = Clock.Ms - from;
                }
                else
                {
                    var p = new POINT((int)Math.Round(J.Num(cmd, "x", 0)), (int)Math.Round(J.Num(cmd, "y", 0)));
                    var skip = new HashSet<uint>();
                    foreach (double pid in J.Nums(cmd, "exclude")) skip.Add((uint)pid);
                    skip.Add(Program.ParentPid);
                    Hit hit = Windows.At(p, skip, 0, null);
                    if (hit.Window == IntPtr.Zero) { Out.Error(id, "no_window"); return; }
                    h = hit.Window;
                    // (a window found by a point, never hovered: whether it is private is said here,
                    // as the watch says it of a window hovered. A blob dropped on a password manager,
                    // a private browsing window or a remote desktop, or one under secure input, reads
                    // nothing: companion.ts dropOn, explain.ts)
                    if (Watcher.PointReadPrivate(h)) { Out.Error(id, "private"); return; }
                }
                bool fast = J.Str(cmd, "level") == "fast";
                long tapHeldMs;
                var answer = ReadWindow(h, fast, out tapHeldMs);
                if (answer == null) { Out.Error(id, "capture_failed"); return; }
                answer["id"] = id;
                // (how long it waited: for a window gone off screen a moment, and for a tap's verdict)
                if (heldMs > 50 || tapHeldMs >= 10) answer["heldMs"] = heldMs + tapHeldMs;
                Out.Send(answer);
            }
            catch (Exception e)
            {
                Out.Log("read failed: " + e.GetType().Name);
                Out.Error(id, "capture_failed");
            }
        }

        /**
         * A read's answer, {"ev":"read"}: `app`, `bundle`, `title`, `window`, `pid`, `frame`, `lines`
         * (each with `t`, `c`, a box and its `words` with boxes), `captureMs`, `ocrMs`, `level`
         * ("fast" for a glance, "accurate"), `ground`, `wordless` and `guessed` (0 here: the reader
         * places every word it reads); and, on a read asked for accurately only, `paper` (none when
         * it fills the window or cannot be told), `rules`: the lines the page draws for an answer
         * (Rules.cs: solid, dotted or dashed; on a dark page its light ones too), thin rects, an empty
         * list when there are none, `ink` (Geometry.cs) and `inkMs`. A glance measures none of them,
         * even one read again in full. Every box and point in screen pixels.
         */
        /** A glance at a window this wide (pixels) or wider is read halved; and at any width on a
         *  display of this scale or more, where a halved picture is still a pixel a point. */
        const int HALVE_WIDER = 3200;
        const double HALVE_SCALE = 2;
        /** A halved glance that found fewer than this share of the lines the window's last careful
         *  read found (KNOWN_LINES of them at the least) is read again in full: small text went. */
        const double FEWER_SHARE = 0.6;
        const int KNOWN_LINES = 5;
        static readonly Dictionary<long, int> carefulLines = new Dictionary<long, int>();

        /** Whether a glance's picture, `width` pixels wide on a display of `scale`, is read halved. */
        public static bool HalvesGlance(int width, double scale)
        {
            return scale >= HALVE_SCALE || width > HALVE_WIDER;
        }

        /** Whether a halved glance that found `found` lines is read again in full, the window's last
         *  careful read having found `known` (-1: none yet) and the window not being blank. */
        public static bool GlanceRereads(int found, int known, bool blank)
        {
            if (blank) return false;
            return found == 0 || (known >= KNOWN_LINES && found < known * FEWER_SHARE);
        }

        public static Dictionary<string, object> ReadWindow(IntPtr h, bool fast, out long tapHeldMs)
        {
            tapHeldMs = 0;
            RECT frame = Win32.FrameOf(h);
            AppInfo app = Apps.OfWindow(h);
            string title = Apps.TabTitle(app, Win32.TextOf(h));
            long t0 = Clock.Ms;
            bool fromScreen;
            Picture pic = Capture.Window(h, frame, out fromScreen);
            if (pic == null) return null;
            Look look = Capture.Thumb(frame);
            // (a glance's look is the watch's baseline only while the window holds still)
            Watcher.Remember(h, look, !fast);
            long captureMs = Clock.Ms - t0;
            // (the picture is taken; its words wait while a companion tap is being judged, so the tap's
            // own words are not read behind them: the Mac's tapsJudged)
            tapHeldMs = Watcher.TapsJudged(Watcher.TAP_HOLD_MS);
            double scale = 1;
            Picture read = pic;
            if (fast && HalvesGlance(pic.W, Win32.ScaleOf(h))) { read = Capture.Half(pic); scale = 2; }
            long t1 = Clock.Ms;
            // (the reader another whole window's read is using is waited for WHOLE_GATE_MS at the most,
            // and a read stuck past READ_MS is given up: either answers capture_failed, never a wait for
            // ever that holds every read after it)
            List<OcrLine> lines = Ocr.TryRead(read, frame.Left, frame.Top, scale, Ocr.WHOLE_GATE_MS);
            if (lines == null) { Out.Log("read: the text reader stayed busy " + Ocr.WHOLE_GATE_MS + " ms"); return null; }
            string level = fast ? "fast" : "accurate";
            long key = h.ToInt64();
            int known;
            lock (carefulLines) if (!carefulLines.TryGetValue(key, out known)) known = -1;
            // A halved glance that found nothing, or clearly fewer lines than the last careful read, on
            // a window that is not blank reads once more, in full.
            if (fast && scale > 1 && GlanceRereads(lines.Count, known, Diff.Blank(look)))
            {
                List<OcrLine> full = Ocr.TryRead(pic, frame.Left, frame.Top, 1, Ocr.WHOLE_GATE_MS);
                if (full != null) { lines = full; level = "accurate"; }
            }
            if (!fast)
                lock (carefulLines)
                {
                    if (carefulLines.Count >= 64 && !carefulLines.ContainsKey(key)) carefulLines.Clear();
                    carefulLines[key] = lines.Count;
                }
            long ocrMs = Clock.Ms - t1;
            double ground = Diff.Ground(look);
            // What else the page draws, from the whole picture before it goes: never a glance's, even
            // one read again in full.
            List<Rule> rules = null;
            PageGeometry geometry = null;
            long inkMs = 0;
            if (!fast)
            {
                long t2 = Clock.Ms;
                double windowScale = Win32.ScaleOf(h);
                geometry = Geometry.Of(pic, frame.Left, frame.Top, windowScale, lines);
                rules = Rules.Of(pic, frame.Left, frame.Top, windowScale, lines, ground).FindAll(r => Geometry.OnPaper(r, geometry));
                inkMs = Clock.Ms - t2;
            }
            var outLines = new List<object>();
            foreach (var l in lines)
            {
                var words = new List<object>();
                foreach (var w in l.Words)
                    words.Add(new Dictionary<string, object> { { "t", w.T }, { "x", J.R(w.X) }, { "y", J.R(w.Y) }, { "w", J.R(w.W) }, { "h", J.R(w.H) } });
                outLines.Add(new Dictionary<string, object>
                {
                    { "t", l.T }, { "c", 1 }, { "x", J.R(l.X) }, { "y", J.R(l.Y) }, { "w", J.R(l.W) }, { "h", J.R(l.H) }, { "words", words },
                });
            }
            var answer = new Dictionary<string, object>
            {
                { "ev", "read" }, { "app", app.Name }, { "bundle", app.Bundle }, { "title", title },
                { "window", h.ToInt64() }, { "pid", (long)app.Pid }, { "frame", J.Frame(frame) }, { "lines", outLines },
                { "captureMs", captureMs }, { "ocrMs", ocrMs }, { "level", level }, { "ground", ground },
                { "wordless", 0 }, { "guessed", 0 },
            };
            if (rules != null)
            {
                var outRules = new List<object>();
                foreach (var r in rules) outRules.Add(Geometry.RuleBox(r));
                answer["rules"] = outRules;
                if (geometry != null) Geometry.Fields(geometry, answer);
                answer["inkMs"] = inkMs;
            }
            return answer;
        }
    }

    public static class Turner
    {
        const int POLL_MS = 100;
        const int KEY_GAP_MS = 250;
        /** Marks the helper's own input, so it never reports its own scroll as the student's. */
        public static readonly IntPtr POSTED_BY_US = new IntPtr(0x54555452); // "TUTR"
        static readonly Dictionary<long, bool> Cancelled = new Dictionary<long, bool>();

        public static void Cancel(long id) { lock (Cancelled) Cancelled[id] = true; }
        static bool IsCancelled(long id) { lock (Cancelled) { bool c; return Cancelled.TryGetValue(id, out c) && c; } }

        public static void Turn(Dictionary<string, object> cmd, long id)
        {
            // (its keys are no student's: Watcher.KeyTurning; a wait for the student's own turn posts none)
            var h = new IntPtr((long)J.Num(cmd, "window", 0));
            bool keys = J.Str(cmd, "how") == "key";
            if (keys) Watcher.KeyTurning(h, true);
            try { DoTurn(cmd, id); }
            catch (Exception e) { Out.Log("turn failed: " + e.GetType().Name); Out.Error(id, "capture_failed"); }
            finally
            {
                if (keys) Watcher.KeyTurning(h, false);
                lock (Cancelled) Cancelled.Remove(id);
            }
        }

        static void DoTurn(Dictionary<string, object> cmd, long id)
        {
            var h = new IntPtr((long)J.Num(cmd, "window", 0));
            uint pid = (uint)J.Num(cmd, "pid", 0);
            string how = J.Str(cmd, "how");
            int timeout = (int)Math.Max(100, Math.Min(600000, J.Num(cmd, "timeoutMs", 4000)));
            int count = (int)Math.Max(1, Math.Min(50, J.Num(cmd, "count", 1)));
            double dy = Math.Max(-20000, Math.Min(20000, J.Num(cmd, "dy", 0)));
            bool still = J.Bool(cmd, "still") && how == "manual";
            if (!Win32.IsWindow(h) || !Windows.OnScreen(h)) { Out.Error(id, "window_gone"); return; }
            if (pid != 0 && Apps.OfWindow(h).Pid != pid && Win32.PidOf(h) != pid) { Out.Error(id, "no_window"); return; }

            RECT frame = Win32.FrameOf(h);
            Look before = Capture.Thumb(frame);
            Look lastRead = Watcher.LastRead(h);
            if (J.Bool(cmd, "unlessMoved") && !still && lastRead != null && Diff.Middle(before, lastRead) > Diff.CHANGED_ABOVE)
            {
                Out.Send(new Dictionary<string, object> { { "id", id }, { "ev", "turned" }, { "changed", true }, { "settleMs", 0 }, { "moved", true } });
                return;
            }

            bool? front = null;
            if (how == "scroll")
            {
                var at = new POINT((int)Math.Round(J.Num(Sub(cmd, "at"), "x", frame.Left + frame.Width / 2)), (int)Math.Round(J.Num(Sub(cmd, "at"), "y", frame.Top + frame.Height / 2)));
                if (!frame.Contains(at)) at = new POINT(frame.Left + frame.Width / 2, frame.Top + frame.Height / 2);
                Watcher.QuietTurn(h);
                Scroll(h, at, dy, id);
            }
            else if (how == "key")
            {
                ushort vk = KeyOf(J.Str(cmd, "key"));
                if (vk == 0) { Out.Error(id, "bad_command"); return; }
                IntPtr fg = Win32.GetAncestor(Win32.GetForegroundWindow(), Win32.GA_ROOT);
                if (fg != h) { Win32.SetForegroundWindow(h); Thread.Sleep(80); fg = Win32.GetAncestor(Win32.GetForegroundWindow(), Win32.GA_ROOT); }
                front = fg == h;
                // (a key only ever goes to the window being read, never to whatever the student types into)
                if (front == true)
                {
                    Watcher.QuietTurn(h);
                    for (int i = 0; i < count && !IsCancelled(id); i++)
                    {
                        if (i > 0) Thread.Sleep(KEY_GAP_MS);
                        PressKey(vk);
                    }
                }
            }

            // Settling: a thumbnail every POLL_MS until the window has changed and two in a row agree.
            long start = Clock.Ms, until = start + timeout;
            Look prev = before, now = before;
            bool changed = false;
            while (Clock.Ms < until)
            {
                if (IsCancelled(id)) { Out.Error(id, "cancelled"); return; }
                Thread.Sleep(POLL_MS);
                if (!Win32.IsWindow(h)) { Out.Error(id, "window_gone"); return; }
                now = Capture.Thumb(Win32.FrameOf(h));
                bool agree = Diff.Mean(now, prev) < Diff.SETTLED_BELOW;
                if (still && agree)
                {
                    bool moved = lastRead == null || Diff.Middle(now, lastRead) > Diff.CHANGED_ABOVE;
                    Out.Send(new Dictionary<string, object> { { "id", id }, { "ev", "turned" }, { "changed", moved }, { "settleMs", Clock.Ms - start }, { "moved", false }, { "still", true } });
                    return;
                }
                if (!changed && Diff.Mean(now, before) > Diff.CHANGED_ABOVE) changed = true;
                if (changed && agree) break;
                prev = now;
            }
            var answer = new Dictionary<string, object>
            {
                { "id", id }, { "ev", "turned" }, { "changed", changed || Diff.Mean(now, before) > Diff.CHANGED_ABOVE },
                { "settleMs", Clock.Ms - start }, { "moved", false },
            };
            if (front.HasValue) answer["front"] = front.Value;
            if (still) answer["still"] = false;
            Out.Send(answer);
        }

        static Dictionary<string, object> Sub(Dictionary<string, object> m, string key)
        {
            object v;
            return m.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        static ushort KeyOf(string key)
        {
            switch (key)
            {
                case "right": return 0x27;
                case "left": return 0x25;
                case "pagedown": return 0x22;
                case "pageup": return 0x21;
                case "down": return 0x28;
                case "up": return 0x26;
                default: return 0;
            }
        }

        static void PressKey(ushort vk)
        {
            var down = new INPUT { type = Win32.INPUT_KEYBOARD };
            down.u.ki = new KEYBDINPUT { wVk = vk, dwFlags = Win32.KEYEVENTF_EXTENDEDKEY, dwExtraInfo = POSTED_BY_US };
            var up = down;
            up.u.ki.dwFlags = Win32.KEYEVENTF_EXTENDEDKEY | Win32.KEYEVENTF_KEYUP;
            Win32.SendInput(2, new[] { down, up }, System.Runtime.InteropServices.Marshal.SizeOf(typeof(INPUT)));
        }

        /**
         * A scroll of `dy` points (positive shows later content) at `at`, where the Mac posts its wheel:
         * a notch (120 wheel units) per WheelPoints of content, in steps of one notch at most, 12 ms apart. The wheel goes to
         * the window at `at` when it is part of the one being read (else to that window itself), so a
         * sidebar under the cursor or another app lying over `at` never takes it. Only with the cursor
         * resting on `at` is it the system's own wheel, which goes where the cursor is.
         */
        static void Scroll(IntPtr h, POINT at, double dy, long id)
        {
            // (120 wheel units are one notch, which moves as many lines as Windows is set to)
            int total = (int)Math.Round(Math.Abs(dy) / Win32.WheelPoints(Win32.FrameOf(h), Win32.ScaleOf(h)) * 120);
            int sign = dy >= 0 ? -1 : 1;
            POINT cursor;
            Win32.GetCursorPos(out cursor);
            bool atCursor = Math.Abs(cursor.X - at.X) <= 4 && Math.Abs(cursor.Y - at.Y) <= 4
                && Windows.At(cursor, null, Program.ParentPid, null).Window == h;
            IntPtr target = Win32.WindowFromPoint(at);
            if (target == IntPtr.Zero || Win32.GetAncestor(target, Win32.GA_ROOT) != h) target = h;
            // (a window Windows stretches is told the point in its own, smaller coordinates)
            POINT posted = at;
            try { Win32.PhysicalToLogicalPointForPerMonitorDPI(target, ref posted); } catch (EntryPointNotFoundException) { posted = at; }
            while (total > 0 && !IsCancelled(id))
            {
                int step = Math.Min(120, total);
                total -= step;
                int delta = sign * step;
                if (atCursor)
                {
                    var wheel = new INPUT { type = Win32.INPUT_MOUSE };
                    wheel.u.mi = new MOUSEINPUT { mouseData = delta, dwFlags = Win32.MOUSEEVENTF_WHEEL, dwExtraInfo = POSTED_BY_US };
                    Win32.SendInput(1, new[] { wheel }, System.Runtime.InteropServices.Marshal.SizeOf(typeof(INPUT)));
                }
                else
                {
                    long w = ((long)(short)delta) << 16;
                    long l = ((long)(ushort)posted.Y << 16) | (ushort)posted.X;
                    Win32.PostMessage(target, Win32.WM_MOUSEWHEEL, new IntPtr(w), new IntPtr(l));
                }
                Thread.Sleep(12);
            }
        }
    }
}
