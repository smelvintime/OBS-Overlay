// YouTube link in, MP3 or MP4 in the Downloads folder out. The page is mp3.html.
//
// The rule this file is built around: it costs nothing until someone presses
// the button. There is no startup hook, no timer and no thread waiting for work.
// A list of videos gets one thread, that thread ends with the list, and the tools it runs
// are separate processes that exit and hand all their memory back.
//
// The tools (yt-dlp, the Deno runtime it needs for YouTube, and ffmpeg) are not
// in this repo or in the exe. They are fetched from their own projects' release
// pages the first time a conversion is asked for, checked against a SHA-256,
// and kept in %APPDATA%\NowPlayingOverlay\mp3. Someone who never converts
// anything never downloads them.
//
// While a job runs it may well be sharing the machine with a game and a live
// stream, so everything runs below normal priority and the download is capped.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace NowPlaying {

  static class Mp3 {

    const int MaxHours = 3;
    const string RateLimit = "2M";      // bytes/s; a song still takes seconds
    const int JobTimeoutMs = 45 * 60 * 1000;

    // Nightly, because YouTube fixes land there first.
    const string YtDlpBase = "https://github.com/yt-dlp/yt-dlp-nightly-builds/releases/latest/download/";
    const string DenoUrl = "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip";
    // Pinned: this project publishes no checksums, and an old ffmpeg encodes
    // MP3 just as well as a new one.
    const string FfmpegUrl = "https://github.com/eugeneware/ffmpeg-static/releases/download/b6.1.1/ffmpeg-win32-x64.gz";
    const string FfmpegSha = "8883a3dffbd0a16cf4ef95206ea05283f78908dbfb118f73c83f4951dcc06d77";

    // A failure whose message is meant for the person looking at the page.
    class JobError : Exception { public JobError(string m) : base(m) { } }
    class Cancelled : Exception { }

    // ------------------------------------------------------------------ state
    // One line of the list on the page. Everything here is guarded by _lock.
    class Job {
      public int N;                     // what the page calls it
      public string Id, Kind, Quality, Format;
      public bool Cover;
      public string State = "waiting";  // waiting|setup|downloading|converting|done|error
      public string Detail = "Waiting for its turn...", Title = "", By = "", File = "";
      public int Percent = -1;          // -1 = not known
      public volatile bool Cancel;
      public bool Finished { get { return State == "done" || State == "error"; } }
    }

    const int MaxWaiting = 50;

    // Videos are done one after another. Side by side they would multiply the
    // memory and fight a live stream for the connection.
    static readonly object _lock = new object();
    static readonly List<Job> _jobs = new List<Job>();
    static Job _cur;                    // the one being worked on
    static int _lastN;
    static bool _busy;                  // the worker thread exists
    static Process _proc;

    internal static bool Busy { get { lock (_lock) return _busy; } }

    static bool Cancelling { get { lock (_lock) return _cur != null && _cur.Cancel; } }

    static void Set(string state, string detail, int percent) {
      lock (_lock) { _cur.State = state; _cur.Detail = detail; _cur.Percent = percent; }
    }

    internal static string StatusJson() {
      lock (_lock) {
        var sb = new StringBuilder("{\"busy\":" + (_busy ? "true" : "false") + ",\"items\":[");
        foreach (Job j in _jobs) {
          if (sb[sb.Length - 1] == '}') sb.Append(',');
          sb.Append("{\"n\":" + j.N.ToString(CultureInfo.InvariantCulture)
             + ",\"id\":" + TwitchChat.Qs(j.Id)
             + ",\"kind\":" + TwitchChat.Qs(j.Kind)
             + ",\"quality\":" + TwitchChat.Qs(j.Quality)
             + ",\"state\":" + TwitchChat.Qs(j.State)
             + ",\"detail\":" + TwitchChat.Qs(j.Detail)
             + ",\"cover\":" + (j.Cover ? "true" : "false")
             + ",\"title\":" + TwitchChat.Qs(j.Title)
             + ",\"by\":" + TwitchChat.Qs(j.By)
             + ",\"file\":" + TwitchChat.Qs(j.File.Length > 0 ? Path.GetFileName(j.File) : "")
             + ",\"percent\":" + j.Percent.ToString(CultureInfo.InvariantCulture) + "}");
        }
        return sb.Append("]}").ToString();
      }
    }

    // ------------------------------------------------------------------- link
    // The video id, or null. Only a URL rebuilt from this id is ever handed to
    // yt-dlp, so nothing typed into the page reaches a command line.
    internal static string VideoId(string text) {
      foreach (Match m in Regex.Matches(text ?? "", @"https?://[^\s<>""|]+")) {
        Uri u;
        if (!Uri.TryCreate(m.Value, UriKind.Absolute, out u)) continue;
        string host = u.Host.ToLowerInvariant();
        string[] parts = u.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) continue;
        string id = "";
        if (host == "youtu.be") id = parts[0];
        else if (host == "youtube.com" || host == "www.youtube.com"
              || host == "m.youtube.com" || host == "music.youtube.com") {
          if (parts[0] == "watch") {
            var q = Regex.Match(u.Query, @"[?&]v=([^&]*)");
            if (q.Success) id = q.Groups[1].Value;
          } else if (parts.Length > 1
                  && (parts[0] == "shorts" || parts[0] == "live" || parts[0] == "embed")) id = parts[1];
        }
        if (Regex.IsMatch(id, @"^[A-Za-z0-9_-]{11}\z")) return id;
      }
      return null;
    }

    // The page's choices as yt-dlp arguments, or null for anything the page does
    // not offer. Like the link, what was sent is only ever compared, never
    // copied onto the command line.
    internal static string FormatArgs(string kind, string quality, bool cover) {
      string a;
      if (kind == "mp3" && (quality == "320" || quality == "192" || quality == "128"))
        a = "-f bestaudio/best -x --audio-format mp3 --audio-quality " + quality + "K";
      // H.264 and AAC because everything plays and edits them. YouTube has them
      // ready made up to 1080p, so nothing is re-encoded and the CPU stays quiet.
      else if (kind == "mp4" && (quality == "1080" || quality == "720" || quality == "480"))
        a = "-f bv*+ba/b -S res:" + quality + ",vcodec:h264,acodec:aac --merge-output-format mp4 --remux-video mp4";
      else return null;
      return a + " --embed-metadata" + (cover ? " --embed-thumbnail --convert-thumbnails jpg" : "");
    }

    // ---------------------------------------------------------------- control
    internal static bool Start(string text, string kind, string quality, bool cover, out string err) {
      if (!Add(text, kind, quality, cover, out err)) return false;
      lock (_lock) {
        if (_busy) return true;          // the worker will get to it
        _busy = true;
      }
      var t = new Thread(Work);
      t.IsBackground = true;
      t.Priority = ThreadPriority.BelowNormal;
      t.Start();
      return true;
    }

    // Puts one video on the list. Each keeps the choices it was added with.
    internal static bool Add(string text, string kind, string quality, bool cover, out string err) {
      err = "";
      string id = VideoId(text);
      if (id == null) { err = "That doesn't look like a link to a YouTube video."; return false; }
      string format = FormatArgs(kind, quality, cover);
      if (format == null) { err = "Reload this page and pick the options again."; return false; }
      lock (_lock) {
        // Finished ones stay so they can still be played, up to a point.
        while (_jobs.Count >= 2 * MaxWaiting && _jobs.Exists(j => j.Finished))
          _jobs.RemoveAt(_jobs.FindIndex(j => j.Finished));
        if (_jobs.Exists(j => !j.Finished && j.Id == id && j.Format == format)) {
          err = "That one is already on the list."; return false;
        }
        if (_jobs.FindAll(j => !j.Finished).Count >= MaxWaiting) {
          err = "The list is full. Add more when some have finished."; return false;
        }
        _jobs.Add(new Job { N = ++_lastN, Id = id, Kind = kind, Quality = quality, Format = format, Cover = cover });
      }
      return true;
    }

    // One video, or everything when n is 0. Finished ones stay as they are.
    internal static void Cancel(int n) {
      Process p = null;
      lock (_lock) {
        _jobs.RemoveAll(j => j.State == "waiting" && (n == 0 || j.N == n));
        if (_cur != null && !_cur.Finished && (n == 0 || _cur.N == n)) {
          _cur.Cancel = true;
          p = _proc;
        }
      }
      if (p != null) KillTree(p);
    }

    // Tidies the list. The files themselves stay.
    internal static void ClearFinished() { lock (_lock) _jobs.RemoveAll(j => j.Finished); }

    // For when the app itself is closing: the tools are separate programs and
    // would otherwise carry on without it. Kept short because on a restart the
    // new copy is already waiting for our port, and gives up after 3 seconds.
    internal static void Stop() {
      Cancel(0);
      for (int i = 0; i < 15 && Busy; i++) Thread.Sleep(100);
    }

    // A finished video's file, or "".
    internal static string FileOf(int n) {
      lock (_lock) {
        Job j = _jobs.Find(x => x.N == n);
        return j == null ? "" : j.File;
      }
    }

    // Opens the Downloads folder with the finished file selected. The path is
    // the one this class wrote, never one from the request.
    internal static void ShowFile(int n) {
      string f = FileOf(n);
      if (f.Length == 0) return;
      try {
        string args = File.Exists(f) ? "/select,\"" + f + "\"" : "\"" + Path.GetDirectoryName(f) + "\"";
        using (Process.Start("explorer.exe", args)) { }
      } catch (Exception ex) { AppLog.Write("mp3: could not open the folder: " + ex.Message); }
    }

    // -------------------------------------------------------------------- job
    static string Dir() {
      return Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "NowPlayingOverlay", "mp3");
    }
    static string Tool(string name) { return Path.Combine(Dir(), name); }

    // Works down the list, then ends, so an empty list has no thread.
    static void Work() {
      while (true) {
        Job j;
        lock (_lock) {
          _cur = j = _jobs.Find(x => x.State == "waiting");
          if (j == null) { _busy = false; return; }
          j.State = "setup"; j.Detail = "Starting...";
        }
        Run(j);
      }
    }

    static void Run(Job job) {
      string id = job.Id, format = job.Format, ext = "." + job.Kind;
      string work = Path.Combine(Dir(), "work");
      try {
        Wipe(work);                      // leftovers from a job the app died in
        Directory.CreateDirectory(work);
        EnsureTools();
        try {
          Convert(id, format, ext, work);
        } catch (JobError) {
          // YouTube changing something is the usual reason this breaks. If a
          // newer yt-dlp exists, get it and try once more before giving up.
          if (Cancelling || !UpdateYtDlp()) throw;
          Wipe(work);
          Directory.CreateDirectory(work);
          Convert(id, format, ext, work);
        }

        string[] made = Directory.GetFiles(work, "*" + ext);
        if (made.Length == 0) throw new JobError("YouTube didn't return anything for that video.");
        string dest = FreeName(DownloadsDir(), Path.GetFileNameWithoutExtension(made[0]), ext);
        File.Move(made[0], dest);
        lock (_lock) job.File = dest;
        Set("done", "Saved to your Downloads folder.", 100);
        AppLog.Write("mp3: converted " + id);
      } catch (Exception ex) {
        if (Cancelling || ex is Cancelled) lock (_lock) _jobs.Remove(job);
        else {
          AppLog.Write("mp3: " + id + " failed: " + ex.Message);
          Set("error", Friendly(ex), -1);
        }
      } finally {
        Wipe(work);
      }
    }

    static void Convert(string id, string format, string ext, string work) {
      Set("downloading", "Finding the video...", -1);
      string live = "", stderr;
      double seconds = 0;
      string args = "--ignore-config --no-playlist --no-warnings --newline --progress --socket-timeout 20"
        + " --js-runtimes \"deno:" + Tool("deno.exe") + "\""
        + " --ffmpeg-location \"" + Dir() + "\""
        + " --cache-dir \"" + Path.Combine(Dir(), "cache") + "\""
        + " --match-filters \"!is_live & live_status!=?is_upcoming & duration<=?" + (MaxHours * 3600) + "\""
        + " --limit-rate " + RateLimit
        + " " + format
        // Machine-readable lines for the reader below; %()j is ASCII-only JSON.
        + " --print \"pre_process:@info %(live_status)s %(duration)s %(title)j\""
        + " --print \"pre_process:@by %(artist,channel,uploader|)j\""
        + " --print \"post_process:@convert\""
        + " --progress-template \"download:@pct %(info.vcodec)s %(progress._percent_str)s\""
        + " --windows-filenames -o \"" + Path.Combine(work, "%(title).150B.%(ext)s") + "\""
        + " -- https://www.youtube.com/watch?v=" + id;

      int code = Exec(Tool("yt-dlp.exe"), args, work, delegate(string line) {
        if (line.StartsWith("@info ", StringComparison.Ordinal)) {
          string[] f = line.Split(new[] { ' ' }, 4);
          if (f.Length < 4) return;
          live = f[1];
          double.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds);
          string title = JsonText(f[3]);
          lock (_lock) _cur.Title = title;
        } else if (line.StartsWith("@by ", StringComparison.Ordinal)) {
          string by = JsonText(line.Substring(4));
          lock (_lock) _cur.By = by;
        } else if (line.StartsWith("@pct ", StringComparison.Ordinal)) {
          double pct;
          string[] f = line.Split(new[] { ' ' }, 3);
          if (f.Length == 3 && double.TryParse(f[2].Trim().TrimEnd('%'), NumberStyles.Float,
                                               CultureInfo.InvariantCulture, out pct))
            // A video arrives as two downloads, so say why the bar starts again.
            Set("downloading", ext == ".mp3" ? "Downloading..."
                             : f[1] == "none" ? "Downloading the sound..." : "Downloading the video...", (int)pct);
        } else if (line == "@convert")
          Set("converting", ext == ".mp3" ? "Turning it into an MP3..." : "Putting the video together...", -1);
      }, out stderr);

      if (Cancelling) throw new Cancelled();
      if (code != 0) {
        AppLog.Write("mp3: yt-dlp said: " + stderr);
        throw new JobError(Explain(stderr));
      }
      if (Directory.GetFiles(work, "*" + ext).Length > 0) return;
      // Exit code 0 and no file means the match filter turned it down.
      if (live == "is_live" || live == "is_upcoming")
        throw new JobError("Live streams don't work until they're over.");
      if (seconds > MaxHours * 3600)
        throw new JobError("That's too long. The limit is " + MaxHours + " hours.");
    }

    // Wrapped because the parser's entry point expects an object.
    static string JsonText(string json) {
      return TwitchEvents.SNavPublic(TwitchEvents.NavPublic("{\"t\":" + json + "}"), "t") ?? "";
    }

    internal static string Explain(string stderr) {
      string s = (stderr ?? "").ToLowerInvariant();
      if (s.Contains("not a bot") || s.Contains("429"))
        return "YouTube is refusing downloads from this connection right now. Try again later.";
      if (s.Contains("confirm your age") || s.Contains("age-restricted"))
        return "That video is age restricted, so it can't be converted.";
      if (s.Contains("private video")) return "That video is private.";
      if (s.Contains("unavailable") || s.Contains("not available")) return "That video isn't available.";
      if (s.Contains("no space left")) return "This PC is out of disk space.";
      return "YouTube wouldn't give up that one. Try again, or try another link.";
    }

    static string Friendly(Exception ex) {
      if (ex is JobError) return ex.Message;
      if (ex is WebException) return "Couldn't download the converter. Check the internet connection and try again.";
      // Starting a tool that was there a moment ago: antivirus, nearly always.
      if (ex is Win32Exception) return "Windows blocked the converter from running. Check Windows Security, then try again.";
      return "Something went wrong: " + ex.Message;
    }

    // --------------------------------------------------------------- processes
    static int Exec(string exe, string args, string temp, Action<string> onLine, out string stderr) {
      var psi = new ProcessStartInfo(exe, args);
      psi.UseShellExecute = false;
      psi.CreateNoWindow = true;
      psi.RedirectStandardOutput = true;
      psi.RedirectStandardError = true;
      psi.WorkingDirectory = Dir();
      // yt-dlp.exe unpacks about 30 MB of itself into TEMP and only tidies up
      // when it exits normally, which a cancelled one does not. Unpacking into
      // the job's own folder means it goes when the job does.
      psi.EnvironmentVariables["TEMP"] = psi.EnvironmentVariables["TMP"] = temp;
      var err = new StringBuilder();
      using (var p = new Process()) {
        p.StartInfo = psi;
        p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) {
          if (e.Data == null) return;
          try { onLine(e.Data); } catch { }    // a progress line is never worth the job
        };
        p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) {
          if (e.Data == null) return;
          lock (err) if (err.Length < 4000) err.Append(e.Data).Append(' ');
        };
        p.Start();
        // Windows passes "below normal" on to child processes, so this covers
        // the ffmpeg and Deno that yt-dlp starts as well.
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        lock (_lock) _proc = p;
        try {
          p.BeginOutputReadLine();
          p.BeginErrorReadLine();
          if (Cancelling) KillTree(p);          // pressed while it was starting
          if (!p.WaitForExit(JobTimeoutMs)) {
            KillTree(p);
            throw new JobError("That took too long, so it was stopped.");
          }
          p.WaitForExit();                     // drains the last output lines
        } finally {
          lock (_lock) _proc = null;
        }
        lock (err) stderr = err.ToString().Trim();
        return p.ExitCode;
      }
    }

    // yt-dlp.exe unpacks itself and runs as a child of its own launcher, so
    // killing just the process we started would leave the real one working.
    static void KillTree(Process p) {
      try {
        var psi = new ProcessStartInfo(
          Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskkill.exe"),
          "/T /F /PID " + p.Id);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        using (var k = Process.Start(psi)) k.WaitForExit(5000);
      } catch { }
      try { if (!p.HasExited) p.Kill(); } catch { }
    }

    // ------------------------------------------------------------------- tools
    static void EnsureTools() {
      Directory.CreateDirectory(Dir());
      string ff = Tool("ffmpeg.exe"), deno = Tool("deno.exe"), yt = Tool("yt-dlp.exe");

      if (!File.Exists(ff)) {
        string gz = ff + ".gz";
        Fetch(FfmpegUrl, gz, FfmpegSha, "First time only: getting the converter (1 of 3)");
        using (var src = new GZipStream(File.OpenRead(gz), CompressionMode.Decompress))
        using (var dst = File.Create(ff + ".part")) src.CopyTo(dst);
        File.Move(ff + ".part", ff);
        File.Delete(gz);
      }

      // yt-dlp raises the oldest Deno it accepts now and then, so this is
      // refreshed a few times a year. A failed refresh keeps the old one.
      bool haveDeno = File.Exists(deno);
      if (!haveDeno || Age(deno).TotalDays > 120) {
        try {
          string zip = deno + ".zip";
          Fetch(DenoUrl, zip, FirstHash(GetText(DenoUrl + ".sha256sum")),
                haveDeno ? "Updating the converter" : "First time only: getting the converter (2 of 3)");
          using (var z = ZipFile.OpenRead(zip))
            z.GetEntry("deno.exe").ExtractToFile(deno + ".part", true);
          File.SetLastWriteTimeUtc(deno + ".part", DateTime.UtcNow);
          Replace(deno + ".part", deno);
          File.Delete(zip);
        } catch (Exception ex) {
          if (!haveDeno || ex is Cancelled) throw;
          AppLog.Write("mp3: could not refresh Deno, keeping the old one: " + ex.Message);
        }
      }

      if (!File.Exists(yt) || Age(Tool("checked.txt")).TotalHours > 24) UpdateYtDlp();
    }

    // True when a different yt-dlp was installed. Throws only when there is
    // none at all to fall back on.
    static bool UpdateYtDlp() {
      string yt = Tool("yt-dlp.exe");
      bool have = File.Exists(yt);
      try {
        Set("setup", "Checking for updates...", -1);
        string want = HashFor(GetText(YtDlpBase + "SHA2-256SUMS"), "yt-dlp.exe");
        bool changed = !have || !want.Equals(HashOf(yt), StringComparison.OrdinalIgnoreCase);
        if (changed) {
          Fetch(YtDlpBase + "yt-dlp.exe", yt + ".part", want,
                have ? "Updating the converter" : "First time only: getting the converter (3 of 3)");
          Replace(yt + ".part", yt);
          AppLog.Write("mp3: installed a new yt-dlp");
        }
        File.WriteAllText(Tool("checked.txt"), "");
        return changed;
      } catch (Exception ex) {
        if (!have || ex is Cancelled) throw;
        AppLog.Write("mp3: could not update yt-dlp, keeping the old one: " + ex.Message);
        return false;
      }
    }

    static HttpWebRequest Req(string url) {
      ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
      var r = (HttpWebRequest)WebRequest.Create(url);
      r.UserAgent = "NowPlayingOverlay/" + BuildInfo.Version;
      r.Timeout = 30000;
      r.ReadWriteTimeout = 60000;
      return r;
    }

    static string GetText(string url) {
      using (var resp = Req(url).GetResponse())
      using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
    }

    static void Fetch(string url, string path, string sha256, string label) {
      Set("setup", label, 0);
      using (var resp = Req(url).GetResponse())
      using (var s = resp.GetResponseStream())
      using (var f = File.Create(path)) {
        long total = resp.ContentLength, got = 0;
        var buf = new byte[81920];
        int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0) {
          if (Cancelling) throw new Cancelled();
          f.Write(buf, 0, n);
          got += n;
          if (total > 0) Set("setup", label, (int)(got * 100 / total));
        }
      }
      if (!HashOf(path).Equals(sha256, StringComparison.OrdinalIgnoreCase)) {
        File.Delete(path);
        throw new JobError("The converter download was damaged. Try again.");
      }
    }

    static string HashOf(string path) {
      using (var sha = SHA256.Create())
      using (var f = File.OpenRead(path))
        return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
    }

    internal static string HashFor(string sums, string name) {
      var m = Regex.Match(sums, @"^([0-9A-Fa-f]{64})[ \t]+\*?" + Regex.Escape(name) + @"\r?$",
                          RegexOptions.Multiline);
      if (!m.Success) throw new JobError("Couldn't verify the converter download. Try again later.");
      return m.Groups[1].Value;
    }

    internal static string FirstHash(string text) {
      var m = Regex.Match(text, @"\b[0-9A-Fa-f]{64}\b");
      if (!m.Success) throw new JobError("Couldn't verify the converter download. Try again later.");
      return m.Value;
    }

    // ------------------------------------------------------------------- files
    static TimeSpan Age(string path) {
      return File.Exists(path) ? DateTime.UtcNow - File.GetLastWriteTimeUtc(path) : TimeSpan.MaxValue;
    }

    static void Replace(string from, string to) {
      if (File.Exists(to)) File.Replace(from, to, null);
      else File.Move(from, to);
    }

    static void Wipe(string dir) {
      // Windows can hold on to a killed program's files for a moment.
      for (int i = 0; i < 10 && Directory.Exists(dir); i++) {
        if (i > 0) Thread.Sleep(100);
        try { Directory.Delete(dir, true); } catch { }
      }
    }

    internal static string FreeName(string dir, string name, string ext) {
      string path = Path.Combine(dir, name + ext);
      for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, name + " (" + i + ")" + ext);
      return path;
    }

    // People move this folder (OneDrive, a second drive), and .NET has no
    // SpecialFolder for it, so ask where Windows itself thinks it is.
    static string DownloadsDir() {
      string dir = null;
      try {
        using (var k = Registry.CurrentUser.OpenSubKey(
                 @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
          if (k != null) dir = k.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") as string;
      } catch { }
      if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
      Directory.CreateDirectory(dir);
      return dir;
    }
  }
}
