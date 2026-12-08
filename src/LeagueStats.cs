// League of Legends game results, read from the League client's own local
// API (the "LCU") on this PC.
//
// Why this and not the Riot web API: dev keys expire every 24 hours and a
// permanent key needs an approved application - unusable for someone who
// just downloaded an overlay. The client that is already running on the
// streaming PC serves the same answers locally with no key, no sign-in and
// no internet dependency, which is the same reasoning that picked the
// Windows media session over per-service music APIs.
//
// The API is unofficial and can shift between patches, so everything here is
// best-effort in the TwitchEvents mould: a missing client, a moved endpoint
// or a weird payload must leave the bot silent with a readable status on the
// dashboard - never a crash, never a wrong announcement.
//
// Like iTunes: the client is only ever read while its process is already
// running. Nothing here can start League.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace NowPlaying {

  static class LeagueStats {

    // ------------------------------------------------------------------ state
    static volatile bool _enabled;                 // driven by the bot's Game stats switch
    static volatile string _status = "off";        // off | no-client | live | error
    static volatile string _detail = "";
    static volatile string _summoner = "";

    static readonly object _resultLock = new object(), _historyLock = new object();
    static string _record = "";                    // "W W L L W", newest first
    static string _lastLine = "";                  // "Victory (12/3/8)"
    static long _newestGameId;
    static string _newestAt = "";

    // Current rank, read from the client rather than typed into a dashboard -
    // a hand-maintained rank is wrong within an hour of playing ranked.
    static string _rankLine = "";                  // "Emerald II - 45 LP (Solo/Duo), 210W 198L this season"
    static DateTime _rankFetchedUtc = DateTime.MinValue;

    public static string Status { get { return _status; } }

    // A monotonically-increasing marker for "a new game landed", so the chat
    // side can tell a fresh result from the one it already posted.
    static long _resultSeq;
    public static long ResultSeq { get { return Interlocked.Read(ref _resultSeq); } }

    public static void SetEnabled(bool on) {
      if (_enabled == on) return;
      _enabled = on;
      if (!on) { _status = "off"; _detail = ""; }
      AppLog.Write("league: tracking " + (on ? "on" : "off"));
    }

    // ------------------------------------------------------------- discovery
    // The lockfile sits beside LeagueClient.exe and exists only while the
    // client runs; it carries the local API's port and password. Found via
    // the live process rather than a hard-coded install path, so a D:\ or
    // moved install works the same.
    //
    // The process route breaks in one common setup: a client launched "as
    // administrator" hides MainModule from this non-elevated app, and until
    // there was a fallback that machine simply read as "not running". So
    // discovery is tiered - live process, then the process COMMAND LINE via
    // WMI (the WMI service is SYSTEM, so elevation does not blind it and it
    // hands over the port and token with no file read at all), then a folder
    // the user typed in, then the spots League installs to by default. The
    // folder tiers only run while a League process is actually visible:
    // process names are public even when the process is protected, and a
    // lockfile with no client behind it is by definition stale.

    // What the last discovery pass learned, for the dashboard: whether a
    // League process exists at all, and which tier found the client. This is
    // the difference between "start League" and "tell me where League is".
    static volatile bool _clientSeen;
    static volatile string _foundVia = "";
    static string _loggedVia = "";       // log tier changes once, not per poll

    public static bool ClientSeen { get { return _clientSeen; } }

    // The gameflow phase, and when it was last actually read. The loop only
    // polls while something wants it, so a phase with no timestamp behind it
    // is a memory, not a fact - and "InProgress" remembered from this morning
    // would block the auto-updater forever.
    static volatile string _phaseNow = "";
    static long _phaseAtTicks;

    public static bool BusyWithGame() {
      if (DateTime.UtcNow.Ticks - Interlocked.Read(ref _phaseAtTicks) > 60 * 10000000L)
        return false;                      // nobody has looked in a minute
      string p = _phaseNow;
      return p == "InProgress" || p == "ChampSelect" || p == "GameStart"
          || p == "Reconnect" || p == "WaitingForStats" || p == "PreEndOfGame"
          || p == "EndOfGame";
    }

    internal static bool FindLockfile(out int port, out string password) {
      port = 0; password = "";
      bool seen = false;
      string via = "";

      // Tier 1: the lockfile beside the live process.
      foreach (var name in new[] { "LeagueClient", "LeagueClientUx" }) {
        System.Diagnostics.Process[] procs = null;
        try {
          procs = System.Diagnostics.Process.GetProcessesByName(name);
          if (procs.Length > 0) seen = true;
          foreach (var p in procs) {
            try {
              string dir = Path.GetDirectoryName(p.MainModule.FileName);
              if (ReadLockfile(Path.Combine(dir, "lockfile"), out port, out password)) {
                via = "process";
                break;
              }
            } catch { }     // an elevated client hides MainModule; try the next
          }
        } catch { }
        finally { if (procs != null) foreach (var p in procs) { try { p.Dispose(); } catch { } } }
        if (via.Length > 0) break;
      }

      // No process, no client - a lockfile found on disk now would be a
      // leftover from a crash, and connecting to it can only mislead.
      if (via.Length == 0 && !seen) {
        _clientSeen = false; _foundVia = "";
        return false;
      }

      // Tier 2: the Ux process's own command line carries --app-port and
      // --remoting-auth-token.
      if (via.Length == 0 && TryCommandLine(out port, out password)) via = "command line";

      // Tier 3: the folder the user typed into the Chat bot tab.
      if (via.Length == 0) {
        string pref = (Program.GetPref("leaguePath") ?? "").Trim().Trim('"');
        if (pref.Length > 0)
          foreach (var dir in PathCandidates(pref))
            if (ReadLockfile(Path.Combine(dir, "lockfile"), out port, out password)) {
              via = "your folder";
              break;
            }
      }

      // Tier 4: where League says it is (Riot's install metadata), then the
      // default install root on every fixed drive.
      if (via.Length == 0)
        foreach (var dir in KnownDirs())
          if (ReadLockfile(Path.Combine(dir, "lockfile"), out port, out password)) {
            via = "install metadata";
            break;
          }

      _clientSeen = seen;
      _foundVia = via;
      if (via != _loggedVia) {
        _loggedVia = via;
        AppLog.Write(via.Length > 0
          ? "league: client found via " + via
          : "league: a League process is running but no tier could reach it "
            + "(elevated client with WMI unavailable?)");
      }
      return via.Length > 0;
    }

    // The client keeps the lockfile open for writing; a plain read throws a
    // sharing violation, so share generously. ProcessName:PID:port:password:protocol
    static bool ReadLockfile(string lf, out int port, out string password) {
      port = 0; password = "";
      try {
        if (!File.Exists(lf)) return false;
        string text;
        using (var fs = new FileStream(lf, FileMode.Open, FileAccess.Read,
                                       FileShare.ReadWrite | FileShare.Delete))
        using (var sr = new StreamReader(fs, Encoding.ASCII))
          text = sr.ReadToEnd();
        var parts = text.Trim().Split(':');
        if (parts.Length >= 5 && int.TryParse(parts[2], out port) && port > 0) {
          password = parts[3];
          return true;
        }
      } catch { }
      return false;
    }

    static bool TryCommandLine(out int port, out string password) {
      port = 0; password = "";
      try {
        using (var s = new System.Management.ManagementObjectSearcher(
            "SELECT CommandLine FROM Win32_Process WHERE Name='LeagueClientUx.exe'"))
        using (var rows = s.Get()) {
          foreach (System.Management.ManagementBaseObject mo in rows) {
            string cmd = mo["CommandLine"] as string;
            if (string.IsNullOrEmpty(cmd)) continue;
            int p;
            string t = ArgValue(cmd, "--remoting-auth-token=");
            if (int.TryParse(ArgValue(cmd, "--app-port="), out p) && p > 0 && t.Length > 0) {
              port = p; password = t;
              return true;
            }
          }
        }
      } catch { }   // WMI can be broken on a given machine; the other tiers stand
      return false;
    }

    // A value in a command line is bare or "quoted"; both end at the next
    // quote or space.
    static string ArgValue(string cmd, string name) {
      int i = cmd.IndexOf(name, StringComparison.OrdinalIgnoreCase);
      if (i < 0) return "";
      i += name.Length;
      if (i < cmd.Length && cmd[i] == '"') {
        int e = cmd.IndexOf('"', i + 1);
        return e < 0 ? "" : cmd.Substring(i + 1, e - i - 1);
      }
      int sp = cmd.IndexOfAny(new[] { ' ', '"' }, i);
      return (sp < 0 ? cmd.Substring(i) : cmd.Substring(i, sp - i)).Trim();
    }

    // People paste whatever Explorer gave them: the install folder, the Riot
    // Games root above it, the exe, even the lockfile itself. Meet all of
    // them rather than teach the difference.
    static List<string> PathCandidates(string p) {
      var list = new List<string>();
      try {
        p = p.Replace('/', '\\').TrimEnd('\\');
        if (p.EndsWith("\\lockfile", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
          p = Path.GetDirectoryName(p);
        if (string.IsNullOrEmpty(p)) return list;
        list.Add(p);
        list.Add(Path.Combine(p, "League of Legends"));
      } catch { }
      return list;
    }

    static List<string> KnownDirs() {
      var list = new List<string>();
      // Riot's own record of the install location - survives any drive letter
      // or custom folder, because the launcher itself reads it.
      try {
        string meta = Path.Combine(
          Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
          "Riot Games", "Metadata", "league_of_legends.live",
          "league_of_legends.live.product_settings.yaml");
        if (File.Exists(meta)) {
          foreach (var line in File.ReadAllLines(meta)) {
            int i = line.IndexOf("product_install_full_path:", StringComparison.OrdinalIgnoreCase);
            if (i < 0) continue;
            string v = line.Substring(i + "product_install_full_path:".Length)
                           .Trim().Trim('"', '\'').Replace('/', '\\').TrimEnd('\\');
            if (v.Length > 0) list.Add(v);
            break;
          }
        }
      } catch { }
      // The default install root, wherever the drive letters landed.
      try {
        foreach (var d in DriveInfo.GetDrives())
          if (d.DriveType == DriveType.Fixed)
            list.Add(Path.Combine(d.Name, "Riot Games", "League of Legends"));
      } catch { }
      return list;
    }

    // ----------------------------------------------------------------- HTTPS
    // Raw SslStream rather than HttpWebRequest, for two reasons that turned
    // out to be the same reason. HttpWebRequest's TLS settings are process
    // GLOBAL (ServicePointManager), so accepting the LCU's self-signed cert
    // would have meant a global validation callback that every Twitch call
    // also flows through - and in practice the global path could not even
    // complete a handshake with the LCU (SecureChannelFailure before
    // validation ever ran). A per-connection SslStream pins trust to exactly
    // one loopback socket and nothing else in the process, the same pattern
    // TwitchChat already uses for IRC-over-TLS.
    //
    // The last transport-level failure rides into the status detail -
    // "starting up" and "the handshake failed" need different people to act.
    static volatile string _lastHttpError = "";

    static readonly object _requestLock = new object();
    static int _requestPort;
    static string _requestPassword = "";
    static long _phaseGeneration;
    internal static long PhaseGeneration { get { return Interlocked.Read(ref _phaseGeneration); } }
    internal static string LcuGet(int port, string password, string path) {
      // ponytail: one client, one in-flight request; use per-client locks only
      // if this application ever supports multiple League clients.
      lock (_requestLock) {
        if (port != _requestPort || password != _requestPassword) {
          _requestPort = port; _requestPassword = password;
          Interlocked.Exchange(ref _phaseAtTicks, 0);
          Interlocked.Increment(ref _phaseGeneration);
        }
        bool phase = path == "/lol-gameflow/v1/gameflow-phase";
        double age = (DateTime.UtcNow.Ticks - Interlocked.Read(ref _phaseAtTicks)) / 10000000.0;
        if (phase && age < 3) return TwitchChat.Qs(_phaseNow);

        byte[] body = LcuGetRaw(port, password, path);
        string result = body == null ? null : Encoding.UTF8.GetString(body);
        if (phase && result != null) {
          string next = result.Trim().Trim('"');
          if (age > 30 || (next != _phaseNow && (next == "ChampSelect" || next == "GameStart" || next == "InProgress")))
            Interlocked.Increment(ref _phaseGeneration);
          _phaseNow = next;
          Interlocked.Exchange(ref _phaseAtTicks, DateTime.UtcNow.Ticks);
        }
        return result;
      }
    }

    static byte[] LcuGetRaw(int port, string password, string path) {
      int status = 0;
      try {
        using (var tcp = new System.Net.Sockets.TcpClient("127.0.0.1", port)) {
          tcp.ReceiveTimeout = 5000;
          tcp.SendTimeout = 5000;
          using (var ssl = new System.Net.Security.SslStream(tcp.GetStream(), false,
                   // Self-signed by design and reachable only over loopback;
                   // this trust never leaves this one connection.
                   delegate { return true; })) {
            ssl.ReadTimeout = ssl.WriteTimeout = 5000;
            ssl.AuthenticateAsClient("127.0.0.1", null,
              System.Security.Authentication.SslProtocols.Tls12, false);

            // Accept must be */*: the JSON endpoints don't care, but the
            // WAD-packaged assets (spell icons, profile icons) stall for
            // seconds when asked for application/json before answering.
            string reqText = "GET " + path + " HTTP/1.1\r\n"
              + "Host: 127.0.0.1:" + port + "\r\n"
              + "Authorization: Basic " + Convert.ToBase64String(
                  Encoding.ASCII.GetBytes("riot:" + password)) + "\r\n"
              + "Accept: */*\r\n"
              + "User-Agent: NowPlayingOverlay\r\n"
              + "Connection: close\r\n\r\n";
            var reqBytes = Encoding.ASCII.GetBytes(reqText);
            ssl.Write(reqBytes, 0, reqBytes.Length);
            ssl.Flush();

            // Read until the response is COMPLETE, not until the server hangs
            // up: the asset service ignores Connection: close and holds the
            // socket open after sending everything, which used to cost a full
            // read-timeout per icon. Content-Length or the chunked terminator
            // says when done; close remains the fallback for anything else.
            var ms = new MemoryStream();
            var buf = new byte[16384];
            int hdrAt = -1; long want = -1; bool isChunked = false;
            while (true) {
              int n;
              try { n = ssl.Read(buf, 0, buf.Length); } catch (IOException) { break; }
              if (n <= 0) break;
              ms.Write(buf, 0, n);
              byte[] soFar = ms.ToArray();
              if (hdrAt < 0) {
                hdrAt = IndexOfHeaderEnd(soFar);
                if (hdrAt >= 0) {
                  string h = Encoding.ASCII.GetString(soFar, 0, hdrAt);
                  isChunked = h.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0;
                  long cl = ContentLengthOf(h);
                  if (cl >= 0) want = hdrAt + 4 + cl;
                }
              }
              if (hdrAt >= 0) {
                if (want >= 0 && ms.Length >= want) break;
                if (isChunked && EndsWithFinalChunk(soFar)) break;
              }
            }

            byte[] all = ms.ToArray();
            int hdrEnd = IndexOfHeaderEnd(all);
            if (hdrEnd < 0) { _lastHttpError = "malformed response"; return null; }
            string head = Encoding.ASCII.GetString(all, 0, hdrEnd);
            string statusLine = head.Split('\r')[0];
            string[] statusParts = statusLine.Split(' ');
            if (statusParts.Length > 1) int.TryParse(statusParts[1], out status);
            if (status != 200) {
              _lastHttpError = statusLine;
              return null;
            }
            int bodyStart = hdrEnd + 4;
            byte[] body;
            if (head.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0) {
              body = DeChunk(all, bodyStart);
            } else {
              body = new byte[all.Length - bodyStart];
              Array.Copy(all, bodyStart, body, 0, body.Length);
            }
            _lastHttpError = "";
            return body;
          }
        }
      } catch (Exception ex) {
        _lastHttpError = ex.GetType().Name + ": " + ex.Message;
        return null;
      }
    }

    static int IndexOfHeaderEnd(byte[] b) {
      for (int i = 0; i + 3 < b.Length; i++)
        if (b[i] == 13 && b[i + 1] == 10 && b[i + 2] == 13 && b[i + 3] == 10) return i;
      return -1;
    }

    static long ContentLengthOf(string head) {
      foreach (var line in head.Split('\n')) {
        int c = line.IndexOf(':');
        if (c <= 0) continue;
        if (!line.Substring(0, c).Trim().Equals("content-length", StringComparison.OrdinalIgnoreCase)) continue;
        long v;
        if (long.TryParse(line.Substring(c + 1).Trim(), out v)) return v;
      }
      return -1;
    }

    // The last thing a chunked body sends is a zero-size chunk: CRLF "0" CRLF
    // CRLF. Trailers would sit between the last two CRLFs, but the LCU sends
    // none, and if it ever did the close-fallback still finishes the read.
    static bool EndsWithFinalChunk(byte[] b) {
      int n = b.Length;
      return n >= 7
          && b[n - 7] == 13 && b[n - 6] == 10 && b[n - 5] == (byte)'0'
          && b[n - 4] == 13 && b[n - 3] == 10 && b[n - 2] == 13 && b[n - 1] == 10;
    }

    // Minimal HTTP/1.1 chunked-transfer decoding, walked in BYTES: a chunk
    // size is an octet count (RFC 7230), so framing must happen before any
    // text decoding - one multi-byte character in a payload would otherwise
    // shift every offset after it. On anything unexpected, return what has
    // been assembled; the JSON parse upstream fails gracefully.
    static byte[] DeChunk(byte[] all, int pos) {
      var outMs = new MemoryStream();
      try {
        while (true) {
          int nl = -1;
          for (int i = pos; i + 1 < all.Length; i++)
            if (all[i] == 13 && all[i + 1] == 10) { nl = i; break; }
          if (nl < 0) break;
          string sizeHex = Encoding.ASCII.GetString(all, pos, nl - pos).Trim();
          int semi = sizeHex.IndexOf(';');
          if (semi >= 0) sizeHex = sizeHex.Substring(0, semi);
          int size = Convert.ToInt32(sizeHex, 16);
          if (size <= 0) break;
          if (nl + 2 + size > all.Length) break;
          outMs.Write(all, nl + 2, size);
          pos = nl + 2 + size + 2;       // skip the chunk's trailing CRLF
        }
      } catch { }
      return outMs.ToArray();
    }

    // ----------------------------------------------------------------- parse
    // Pure: JSON in, results out, no state touched - so /league/test can push
    // a canned payload through the exact code the live path uses.
    // How many ranked games "past 5 ranked" means. Named because the walk
    // below now pages until it has found this many.
    const int RecordLength = 5;

    // The games from one or more pages, one entry per match. Paging a list
    // that is still growing hands back the same match on both sides of a
    // seam, so the id is the identity: counting one twice would be a worse
    // answer than the short count the walk exists to fix. Null means no page
    // parsed at all, which is different from a page with nothing in it.
    static List<object> MergeGames(List<string> pages) {
      var list = new List<object>();
      var seen = new HashSet<long>();
      bool any = false;
      foreach (string json in pages) {
        var games = TwitchEvents.NavPublic(json, "games", "games") as object[];
        if (games == null) continue;
        any = true;
        foreach (var g in games) {
          long id = LNav(g, "gameId");
          if (id != 0 && !seen.Add(id)) continue;
          list.Add(g);
        }
      }
      return any ? list : null;
    }

    internal static bool ParseHistory(string json, out string record, out string lastLine,
                                      out long newestId, out string newestAt) {
      var one = new List<string>();
      one.Add(json);
      return ParseHistoryPages(one, out record, out lastLine, out newestId, out newestAt);
    }

    internal static bool ParseHistoryPages(List<string> pages, out string record, out string lastLine,
                                           out long newestId, out string newestAt) {
      record = ""; lastLine = ""; newestId = 0; newestAt = "";
      try {
        var list = MergeGames(pages);
        if (list == null || list.Count == 0) return false;

        // Sorted here rather than trusting the endpoint's order - the LCU has
        // returned this list both oldest-first and newest-first over the
        // years, and a flipped record reads as five wrong results.
        list.Sort(delegate(object a, object b) {
          return LNav(b, "gameCreation").CompareTo(LNav(a, "gameCreation"));
        });

        var letters = new List<string>();
        for (int i = 0; i < list.Count && letters.Count < RecordLength; i++) {
          // Ranked only. The record is the grind: an ARAM warm-up or a normal
          // with friends polluting "past 5" is how a 3-0 ranked evening reads
          // as 3-2 in chat. Everything else already has its own home - the
          // session tracker counts whatever modes its switches say.
          if (ModeBucket(list[i]) != "ranked") continue;
          object stats = FirstParticipantStats(list[i]);
          if (stats == null) continue;
          // stats.win is a JSON boolean (verified against the live client);
          // Convert.ToString(bool) yields "True"/"False".
          bool win = TwitchEvents.SNavPublic(stats, "win").Equals("True", StringComparison.OrdinalIgnoreCase);
          letters.Add(win ? "W" : "L");
          if (letters.Count == 1) {
            newestId = LNav(list[i], "gameId");
            newestAt = TwitchEvents.SNavPublic(list[i], "gameCreationDate");
            string k = TwitchEvents.SNavPublic(stats, "kills");
            string d = TwitchEvents.SNavPublic(stats, "deaths");
            string s = TwitchEvents.SNavPublic(stats, "assists");
            lastLine = (win ? "Victory" : "Defeat")
                     + (k.Length > 0 ? " (" + k + "/" + d + "/" + s + ")" : "");
          }
        }
        if (letters.Count == 0) return false;
        record = string.Join(" ", letters.ToArray());
        return true;
      } catch { return false; }
    }

    // The end-of-game screen's own data, which is what makes the announcement
    // fast. Match history is the authority on the season, but Riot's copy of
    // it lags the final whistle by up to a minute, and for that whole minute
    // the client itself has known the result perfectly well - it is drawing
    // it on the post-game screen. This payload is that screen's source, and
    // it holds every piece the line needs.
    //
    // Shapes differ from the history payload and are not guessed: captured
    // live from a finished ranked game. WIN is 1/0 here where history uses a
    // JSON boolean; the KDA keys are CHAMPIONS_KILLED / NUM_DEATHS /
    // ASSISTS; and there is no queueId at all, only the queue's name.
    internal static bool ParseEog(string json, out long gameId, out bool ranked,
                                  out bool win, out string lastLine) {
      gameId = 0; ranked = false; win = false; lastLine = "";
      try {
        object root = TwitchEvents.NavPublic(json);
        gameId = LNav(root, "gameId");
        if (gameId == 0) return false;
        // RANKED_SOLO_5x5 is queue 420 - the one ModeBucket counts as ranked,
        // named instead of numbered. Flex is not the grind and never counts.
        string q = TwitchEvents.SNavPublic(root, "queueType").Trim().ToUpperInvariant();
        ranked = q.StartsWith("RANKED_SOLO", StringComparison.Ordinal);

        object stats = TwitchEvents.Nav(root, "localPlayer", "stats");
        if (stats == null) return false;
        if (TwitchEvents.Nav(stats, "WIN") != null) {
          win = LNav(stats, "WIN") == 1;
        } else {
          // No WIN key: read it off the teams instead. Announcing a defeat as
          // a victory is the single most embarrassing thing this line can do,
          // and unlike the record it is never corrected afterwards - history
          // does not re-announce - so it is worth a second way to know.
          long mine = LNav(TwitchEvents.Nav(root, "localPlayer"), "teamId");
          var teams = TwitchEvents.Nav(root, "teams") as object[];
          bool found = false;
          if (teams != null) {
            foreach (var t in teams) {
              if (LNav(t, "teamId") != mine) continue;
              win = TwitchEvents.SNavPublic(t, "isWinningTeam")
                      .Equals("True", StringComparison.OrdinalIgnoreCase);
              found = true;
              break;
            }
          }
          if (!found) return false;   // neither source knows: say nothing
        }

        long k = LNav(stats, "CHAMPIONS_KILLED");
        long d = LNav(stats, "NUM_DEATHS");
        long a = LNav(stats, "ASSISTS");
        lastLine = (win ? "Victory" : "Defeat") + " (" + k + "/" + d + "/" + a + ")";
        return true;
      } catch { gameId = 0; return false; }
    }

    // Pure like ParseHistory: the ranked-stats payload in, the pieces out.
    // The endpoint reports every queue; solo queue is what "!rank" means to a
    // viewer, with flex as the fallback for a flex-only player. Returns true
    // when the payload parsed, even if it held no ranked entry - "unranked"
    // is an answer, not a failure. Master and above carry division "NA",
    // which is the endpoint's way of saying there isn't one.
    internal static bool ParseRankedStats(string json, out string tier, out string div,
                                          out int lp, out int wins, out int losses,
                                          out string queue) {
      tier = ""; div = ""; lp = 0; wins = 0; losses = 0; queue = "";
      try {
        object root = TwitchEvents.NavPublic(json);
        foreach (var q in new[] { "RANKED_SOLO_5x5", "RANKED_FLEX_SR" }) {
          object entry = TwitchEvents.Nav(root, "queueMap", q);
          if (entry == null) continue;
          string t = TwitchEvents.SNavPublic(entry, "tier").Trim();
          if (t.Length == 0 || t == "NONE" || t == "UNRANKED") continue;
          tier = t.Substring(0, 1) + t.Substring(1).ToLowerInvariant();   // EMERALD -> Emerald
          string d = TwitchEvents.SNavPublic(entry, "division").Trim();
          div = (d.Length > 0 && d != "NA") ? d : "";
          int.TryParse(TwitchEvents.SNavPublic(entry, "leaguePoints"), out lp);
          int.TryParse(TwitchEvents.SNavPublic(entry, "wins"), out wins);
          int.TryParse(TwitchEvents.SNavPublic(entry, "losses"), out losses);
          queue = q == "RANKED_SOLO_5x5" ? "Solo/Duo" : "Flex";
          return true;
        }
        return true;   // parsed fine, no ranked entry: tier stays ""
      } catch { return false; }
    }

    static string ComposeRankLine(string tier, string div, int lp, int wins, int losses, string queue) {
      if (tier.Length == 0) return "Unranked this season.";
      string line = tier + (div.Length > 0 ? " " + div : "") + " - " + lp + " LP (" + queue + ")";
      if (wins + losses > 0) line += ", " + wins + "W " + losses + "L this season";
      return line;
    }

    // The ladder flattened to one number, so a day's LP movement can be
    // reported across a promotion or demotion without lying at the border.
    // Divisions are 100 LP, tiers are 400; Master and up have no divisions
    // and continue from Diamond's ceiling.
    internal static int AbsoluteLp(string tier, string div, int lp) {
      string t = tier.ToUpperInvariant();
      var tiers = new[] { "IRON", "BRONZE", "SILVER", "GOLD", "PLATINUM", "EMERALD", "DIAMOND" };
      int ti = Array.IndexOf(tiers, t);
      if (ti >= 0) {
        int di = div == "I" ? 3 : div == "II" ? 2 : div == "III" ? 1 : 0;
        return ti * 400 + di * 100 + lp;
      }
      if (t == "MASTER" || t == "GRANDMASTER" || t == "CHALLENGER") return 7 * 400 + lp;
      return -1;
    }

    // One bounded fetch, shared by the poll loop and an on-demand !rank. The
    // on-demand path exists because the rank command must work even with the
    // Game stats announcer switched off - it costs one local call when a
    // viewer asks, which is the resource model the features page promises.
    static void FetchRank() {
      lock (_historyLock) {
        int port; string pw;
        if (!FindLockfile(out port, out pw)) return;
        // Who before how much. This is reachable from !rank with the tracker
        // switched off, and then the poll loop has never run and nobody has
        // asked the client who is playing - which is the identity the day's LP
        // baseline is filed under.
        RefreshIdentity(port, pw, false);
        _rankFetchedUtc = DateTime.UtcNow; // failures also respect the refresh interval
        string body = LcuGet(port, pw, "/lol-ranked/v1/current-ranked-stats");
        if (body == null) return;
        string tier, div, queue; int lp, wins, losses;
        if (!ParseRankedStats(body, out tier, out div, out lp, out wins, out losses, out queue)) return;
        int abs = AbsoluteLp(tier, div, lp);
        lock (_resultLock) {
          _rankTier = tier; _rankDiv = div; _rankLp = lp;
          _rankWins = wins; _rankLosses = losses; _rankQueue = queue;
          _rankLine = ComposeRankLine(tier, div, lp, wins, losses, queue);
        }
        _rankFetchedUtc = DateTime.UtcNow;
        RollDaySnapshot(abs);
      }
    }

    // What !rank says. Answers from a recent read where possible; otherwise
    // asks the client directly, right now, so the reply is never a stale rank
    // - the entire reason this replaced a hand-typed text command.
    public static string RankCommandLine() {
      if ((DateTime.UtcNow - _rankFetchedUtc).TotalSeconds > 120) FetchRank();
      string line;
      lock (_resultLock) { line = _rankLine; }
      if (line.Length > 0) return line.StartsWith("Unranked") ? line : "Rank: " + line;
      return "Can't check the rank right now - the League client isn't running on this PC.";
    }

    // {rank}/{tier}/{lp}... tokens for a custom !rank template.
    public static void RankParts(out string line, out string tier, out string div,
                                 out int lp, out int wins, out int losses) {
      lock (_resultLock) {
        line = _rankLine; tier = _rankTier; div = _rankDiv;
        lp = _rankLp; wins = _rankWins; losses = _rankLosses;
      }
    }

    // {record}/{last} tokens for a custom !record template.
    public static void RecordParts(out string record, out string last) {
      lock (_resultLock) { record = _record; last = _lastLine; }
    }

    // {ranked}/{normals}/{aram}/{other}/{today} tokens: today's per-mode
    // tallies, the same numbers the session tracker draws. The arrays are
    // fresh per parse and never written after storing - read, don't touch.
    public static void TodayParts(out int[] wins, out int[] losses) {
      lock (_resultLock) { wins = _todayWinsB; losses = _todayLossesB; }
    }
    static int[] _todayWinsB = new int[4], _todayLossesB = new int[4];

    // ------------------------------------------------------- day LP snapshot
    // "How much LP today" needs to remember where the day started, and that
    // memory has to survive an app restart mid-session - so it lives in a
    // file, keyed by local date and summoner. A new day or a different
    // account starts a fresh baseline.
    static string _dayKey = "";      // "2026-08-02|<puuid>"
    static int _dayAbs = -1;
    static bool _dayLoaded;

    // The player half of that key is the puuid, not the display name. A Riot
    // ID change would otherwise read as a different person and restart the
    // day - which became reachable the moment the name started being re-read
    // after every game instead of once at startup.
    static volatile string _puuid = "";

    // "gameName#tagLine", one string so a reader never pairs a new name
    // with an old tag.
    static volatile string _riotId = "";

    // What !livegame answers: op.gg's live-game page for whoever is signed
    // into the client. Asks the client itself the first time, so it works
    // with Game stats off.
    public static string LiveGameLine() {
      if (_riotId.Length == 0) {
        int port; string pw;
        if (FindLockfile(out port, out pw)) RefreshIdentity(port, pw, false);
      }
      string id = _riotId;
      if (id.Length == 0) return "Can't find the League account right now - the client isn't running on this PC.";
      return OpggLiveUrl(id);
    }

    // ponytail: region fixed to NA; map the client's region if a non-NA install shows up.
    internal static string OpggLiveUrl(string riotId) {
      int h = riotId.LastIndexOf('#');
      return "https://op.gg/lol/summoners/na/" + Uri.EscapeDataString(riotId.Substring(0, h))
           + "-" + Uri.EscapeDataString(riotId.Substring(h + 1)) + "/ingame";
    }

    // Name and puuid together, from the one endpoint that has both, so the
    // puuid can never lag the name the day used to be keyed on.
    static void RefreshIdentity(int port, string pw, bool announce) {
      lock (_historyLock) {
        string me = LcuGet(port, pw, "/lol-summoner/v1/current-summoner");
        if (me == null) return;
        object root = TwitchEvents.NavPublic(me);
        string name = TwitchEvents.SNavPublic(root, "displayName");
        if (name.Length == 0) name = TwitchEvents.SNavPublic(root, "gameName");
        string id = TwitchEvents.SNavPublic(root, "puuid");
        string gn = TwitchEvents.SNavPublic(root, "gameName"), tag = TwitchEvents.SNavPublic(root, "tagLine");
        if (gn.Length > 0 && tag.Length > 0) _riotId = gn + "#" + tag;
        if (id.Length > 0 && id != _puuid) {
          lock (_resultLock) {
            EnsureDayLoaded();
            if (_dayKey.Length > 0 && !DayKeyMatches(_dayKey, DayStamp(), id, name)) {
              _pendingTodayId = 0;
            }
            _record = _lastLine = _newestAt = _rankLine = "";
            _rankTier = _rankDiv = _rankQueue = "";
            _rankLp = _rankWins = _rankLosses = 0;
            _hasLpToday = false;
            _newestGameId = _eogAnnouncedId = _historyNewestAny = _cachedNewestAny = _endedGameId = 0;
            Interlocked.Increment(ref _phaseGeneration);
            _historyPages.Clear(); _historyDay = ""; _deepAt = DateTime.MinValue;
            _rankFetchedUtc = DateTime.MinValue;
            _todayJson = "[]"; _todayWinsB = new int[4]; _todayLossesB = new int[4];
            _puuid = id;
          }
        }
        if (name.Length > 0 && name != _summoner) {
          if (announce && _summoner.Length > 0)
            AppLog.Write("league: account is now " + name + " (was " + _summoner + ")");
          _summoner = name;
        }
      }
    }

    // Does a stored key belong to this player, today? The name is accepted as
    // well as the puuid so a baseline written by an older build is inherited
    // rather than thrown away the first time this one runs.
    static bool DayKeyMatches(string stored, string today, string puuid, string name) {
      if (stored == null) return false;
      int bar = stored.IndexOf('|');
      if (bar < 0 || stored.Substring(0, bar) != today) return false;
      string who = stored.Substring(bar + 1);
      return (puuid.Length > 0 && who == puuid) || (name.Length > 0 && who == name);
    }

    // Start a fresh baseline, keep the stored one, re-file it under a better
    // name, or refuse to touch it because we do not know who is playing.
    // Pure, so the sequence that used to zero the day can be replayed with no
    // client and no file.
    internal static string DayVerdict(string storedKey, int storedAbs, string today,
                                      string puuid, string name) {
      if (puuid.Length == 0 && name.Length == 0) return "anonymous";
      if (storedAbs < 0 || !DayKeyMatches(storedKey, today, puuid, name)) return "start";
      return storedKey == today + "|" + (puuid.Length > 0 ? puuid : name) ? "keep" : "refile";
    }

    static string DayPath() {
      string dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "NowPlayingOverlay");
      Directory.CreateDirectory(dir);
      return Path.Combine(dir, "league-day.json");
    }

    // The day file carries two things now: where the day's LP started, and any
    // finished game still waiting for Riot to publish it to match history.
    // Both are answers to "what did I already know before this restart", and
    // both were being lost by living in different places - one in a file, one
    // only in memory.
    //
    // Callers hold _resultLock.
    static void EnsureDayLoaded() {
      if (_dayLoaded) return;
      _dayLoaded = true;
      try {
        string p = DayPath();
        if (!File.Exists(p)) return;
        var d = new System.Web.Script.Serialization.JavaScriptSerializer()
                  .DeserializeObject(File.ReadAllText(p)) as Dictionary<string, object>;
        if (d == null) return;
        object v;
        if (d.TryGetValue("key", out v) && v != null) _dayKey = Convert.ToString(v);
        if (d.TryGetValue("abs", out v) && v != null) _dayAbs = Convert.ToInt32(v);
        if (d.TryGetValue("holdId", out v) && v != null) _pendingTodayId = Convert.ToInt64(v);
        if (d.TryGetValue("holdWin", out v) && v != null) _pendingTodayWin = Convert.ToBoolean(v);
        if (d.TryGetValue("holdDay", out v) && v != null) _pendingTodayDay = Convert.ToString(v);
        if (_pendingTodayId != 0)
          AppLog.Write("league: picked up a held game from before the restart (id "
                       + _pendingTodayId + ", " + (_pendingTodayWin ? "win" : "loss") + ")");
      } catch { }
    }

    static void WriteDayFile() {
      EnsureDayLoaded();       // never write a blank over a good stored baseline
      try {
        var sb = new StringBuilder();
        sb.Append("{\"key\":").Append(TwitchChat.Qs(_dayKey))
          .Append(",\"abs\":").Append(_dayAbs);
        // Only while one is held. An absent hold is the normal state and does
        // not need saying, and the file stays the shape older builds read.
        if (_pendingTodayId != 0) {
          sb.Append(",\"holdId\":").Append(_pendingTodayId)
            .Append(",\"holdWin\":").Append(_pendingTodayWin ? "true" : "false")
            .Append(",\"holdDay\":").Append(TwitchChat.Qs(_pendingTodayDay));
        }
        Files.WriteAtomic(DayPath(), sb.Append('}').ToString());
      } catch { }
    }

    static void RollDaySnapshot(int absNow) {
      if (absNow < 0) return;                       // unranked: nothing to measure
      string today = DateTime.Today.ToString("yyyy-MM-dd");
      string puuid = _puuid, name = _summoner;
      lock (_resultLock) {
        EnsureDayLoaded();
        string verdict = DayVerdict(_dayKey, _dayAbs, today, puuid, name);

        // Never file a baseline under a player we cannot name. !rank reaches
        // FetchRank directly and answers even with the tracker switched off -
        // and with it off the poll loop never runs, so nobody has asked the
        // client who this is. The key came out as "2026-08-08|", which matched
        // nothing, so the day's starting LP was overwritten with wherever the
        // ladder happened to be at that moment... and overwritten a second
        // time when the real name turned up. That is the LP going wrong "sometimes":
        // one !rank during a session with the tracker off was enough to zero
        // the day, at a moment with no obvious connection to it.
        if (verdict == "anonymous") {
          if (_dayAbs >= 0 && _dayKey.StartsWith(today + "|", StringComparison.Ordinal)) {
            _lpToday = absNow - _dayAbs;      // today's baseline still stands
            _hasLpToday = true;
          }
          return;
        }

        string key = today + "|" + (puuid.Length > 0 ? puuid : name);
        if (verdict != "keep") {
          // "refile" is the same player under a better name - a rename, or the
          // first read that knows the puuid. The key is rewritten; the baseline
          // is emphatically not, or the rename would restart the day.
          if (verdict == "start") _dayAbs = absNow;
          _dayKey = key;
          WriteDayFile();
        }
        _lpToday = absNow - _dayAbs;
        _hasLpToday = true;
      }
    }

    static int _lpToday;
    static bool _hasLpToday;
    static string _rankTier = "", _rankDiv = "", _rankQueue = "";
    static int _rankLp, _rankWins, _rankLosses;
    static string _todayJson = "[]";
    // How many pages the last complete read of today needed. Surfaced on the
    // dashboard because a day quietly running past one page is precisely the
    // condition that used to go wrong in silence.
    static int _todayPages = 1;

    // ------------------------------------------------------- overlay support
    // The session tracker polls /league-state every few seconds while it is
    // visible in OBS; each poll stamps this. The loop stays alive for 30s
    // past the last poll, so closing the source really does stop the work.
    static long _wantedUntilTicks;

    public static void NoteOverlayInterest() {
      Interlocked.Exchange(ref _wantedUntilTicks, DateTime.UtcNow.AddSeconds(30).Ticks);
    }

    public static string OverlayJson() {
      string tier, div, queue, line, today, last, record; int lp, w, l, lpT; bool hasLp;
      lock (_resultLock) {
        tier = _rankTier; div = _rankDiv; queue = _rankQueue; line = _rankLine;
        lp = _rankLp; w = _rankWins; l = _rankLosses;
        lpT = _lpToday; hasLp = _hasLpToday;
        today = _todayJson; last = _lastLine; record = _record;
      }
      var sb = new StringBuilder();
      sb.Append('{');
      sb.Append("\"running\":").Append(_status == "live" ? "true" : "false").Append(',');
      sb.Append("\"status\":").Append(TwitchChat.Qs(_status)).Append(',');
      sb.Append("\"detail\":").Append(TwitchChat.Qs(_detail)).Append(',');
      sb.Append("\"summoner\":").Append(TwitchChat.Qs(_summoner)).Append(',');
      sb.Append("\"rank\":{\"tier\":").Append(TwitchChat.Qs(tier))
        .Append(",\"div\":").Append(TwitchChat.Qs(div))
        .Append(",\"lp\":").Append(lp)
        .Append(",\"queue\":").Append(TwitchChat.Qs(queue))
        .Append(",\"wins\":").Append(w)
        .Append(",\"losses\":").Append(l)
        .Append(",\"line\":").Append(TwitchChat.Qs(line)).Append("},");
      sb.Append("\"lpToday\":").Append(hasLp ? _lpTodayStr(lpT) : "null").Append(',');
      sb.Append("\"today\":").Append(today).Append(',');
      sb.Append("\"last\":").Append(TwitchChat.Qs(last)).Append(',');
      sb.Append("\"record\":").Append(TwitchChat.Qs(record));
      sb.Append('}');
      return sb.ToString();
    }

    static string _lpTodayStr(int v) { return v.ToString(System.Globalization.CultureInfo.InvariantCulture); }

    // Today's games from the same history payload, one entry per game with
    // its mode bucket, so the overlay can filter what counts without another
    // trip here. Pure, like the others. "Today" is the local calendar day,
    // and it survives an app restart because it is re-derived from history
    // every time rather than counted as the games happen. Practice tool and
    // tutorials are dropped entirely - a practice-tool "win" is not a game,
    // whatever the history endpoint thinks.
    // wins/losses come back tallied per bucket (ranked, normals, aram, other -
    // the BucketIx order) so !record templates can say "ranked only" without
    // re-walking anything. Fresh arrays every parse; readers treat them as
    // immutable.
    // How far back one request reaches, and how many requests a day is worth.
    // Twenty is what this always asked for; the change is that it can now ask
    // again. Ten pages is two hundred games - past that it is not a day.
    const int HistoryPageSize = 20;
    const int HistoryPagesMax = 10;

    static string HistoryPage(int port, string pw, int page) {
      int beg = page * HistoryPageSize;
      return LcuGet(port, pw,
        "/lol-match-history/v1/products/lol/current-summoner/matches"
        + "?begIndex=" + beg + "&endIndex=" + (beg + HistoryPageSize));
    }

    // Could there be more of today past this page? Only if the page is full
    // AND its oldest game is still on or after midnight - a short page is the
    // end of the account's history, and one that reaches back past midnight
    // has already covered the whole day.
    // A short page is the end of the account's history: there is nothing
    // further back to ask for, whatever else is still unsatisfied.
    static bool PageIsFull(string json) {
      try {
        var games = TwitchEvents.NavPublic(json, "games", "games") as object[];
        return games != null && games.Length >= HistoryPageSize;
      } catch { return false; }
    }

    static int RankedIn(List<string> pages) {
      var list = MergeGames(pages);
      if (list == null) return 0;
      int n = 0;
      foreach (var g in list) if (ModeBucket(g) == "ranked") n++;
      return n;
    }

    static bool MayHoldMoreOfToday(string json, long sinceMs) {
      try {
        var games = TwitchEvents.NavPublic(json, "games", "games") as object[];
        if (games == null || games.Length < HistoryPageSize) return false;
        long oldest = 0;
        foreach (var g in games) {
          long c = LNav(g, "gameCreation");
          if (c != 0 && (oldest == 0 || c < oldest)) oldest = c;
        }
        return oldest == 0 || oldest >= sinceMs;
      } catch { return false; }
    }

    internal static bool ParseToday(string json, long sinceMs, out string gamesJson,
                                    out int[] wins, out int[] losses) {
      var one = new List<string>();
      one.Add(json);
      return ParseTodayPages(one, sinceMs, out gamesJson, out wins, out losses);
    }

    internal static bool ParseTodayPages(List<string> pages, long sinceMs, out string gamesJson,
                                         out int[] wins, out int[] losses) {
      gamesJson = "[]";
      wins = new int[4]; losses = new int[4];
      try {
        var list = MergeGames(pages);
        if (list == null) return false;
        list.Sort(delegate(object a, object b) {
          return LNav(b, "gameCreation").CompareTo(LNav(a, "gameCreation"));
        });
        var sb = new StringBuilder("[");
        int kept = 0;
        for (int i = 0; i < list.Count; i++) {
          if (LNav(list[i], "gameCreation") < sinceMs) break;   // newest-first: done
          string bucket = ModeBucket(list[i]);
          if (bucket.Length == 0) continue;
          object stats = FirstParticipantStats(list[i]);
          if (stats == null) continue;
          bool win = TwitchEvents.SNavPublic(stats, "win").Equals("True", StringComparison.OrdinalIgnoreCase);
          int bi = BucketIx(bucket);
          if (win) wins[bi]++; else losses[bi]++;
          // The tally counts every game of the day; the list the overlay
          // draws squares from stays capped, because past twenty the form
          // row is a barcode.
          if (kept < 20) {
            if (kept > 0) sb.Append(',');
            sb.Append("{\"m\":\"").Append(bucket).Append("\",\"win\":").Append(win ? "true" : "false").Append('}');
            kept++;
          }
        }
        gamesJson = sb.Append(']').ToString();
        return true;
      } catch { return false; }
    }

    static int BucketIx(string bucket) {
      return bucket == "ranked" ? 0 : bucket == "normals" ? 1 : bucket == "aram" ? 2 : 3;
    }

    // Queue IDs are the precise signal (game modes lie: ARAM and URF both
    // say their own thing, customs say CLASSIC). Buckets rather than raw IDs
    // because "count normals or don't" is the decision a streamer actually
    // makes; nobody wants to maintain a queue-ID list in an OBS URL.
    static string ModeBucket(object game) {
      string mode = TwitchEvents.SNavPublic(game, "gameMode").Trim().ToUpperInvariant();
      string type = TwitchEvents.SNavPublic(game, "gameType").Trim().ToUpperInvariant();
      if (mode == "PRACTICETOOL" || mode == "TUTORIAL" || type == "TUTORIAL_GAME") return "";
      long q = LNav(game, "queueId");
      if (q == 440) return "";                       // flex: solo/duo is the only ranked that counts
      if (q == 420) return "ranked";
      if (q == 400 || q == 430 || q == 490) return "normals";
      if (q == 450) return "aram";
      return "other";                               // arena, URF, customs, events
    }

    static long LocalMidnightEpochMs() {
      return (long)(DateTime.Today.ToUniversalTime() - new DateTime(1970, 1, 1)).TotalMilliseconds;
    }

    // The local calendar day, the same stamp the LP-day file keys off - so a
    // game held over from last night is never counted into this morning.
    static string DayStamp() { return DateTime.Today.ToString("yyyy-MM-dd"); }

    // Put one game on the front of today's list. Newest-first, matching what
    // ParseToday builds, and string surgery rather than a re-parse because the
    // list is this file's own output two lines earlier.
    internal static string SpliceToday(string todayJson, bool win) {
      string entry = "{\"m\":\"ranked\",\"win\":" + (win ? "true" : "false") + "}";
      string inner = "";
      if (todayJson != null && todayJson.Length >= 2)
        inner = todayJson.Substring(1, todayJson.Length - 2).Trim();
      return inner.Length == 0 ? "[" + entry + "]" : "[" + entry + "," + inner + "]";
    }

    // This endpoint's participants[] holds only the current player, so the
    // first entry's stats block is the streamer's own numbers.
    static object FirstParticipantStats(object game) {
      var parts = TwitchEvents.Nav(game, "participants") as object[];
      if (parts == null || parts.Length == 0) return null;
      return TwitchEvents.Nav(parts[0], "stats");
    }


    static long LNav(object o, string key) {
      var v = TwitchEvents.Nav(o, key);
      if (v == null) return 0;
      try { return Convert.ToInt64(v); } catch { return 0; }
    }

    // -------------------------------------------------------- the fast lane
    // Which game the end-of-game screen already announced, so the history
    // poll can tell "history has caught up" from "history is still behind".
    static long _eogAnnouncedId;

    // The same game, held for today's tally. Riot publishes a finished game to
    // match history minutes after it ends - twenty-five minutes, on the
    // evening this was found - and today's games are re-derived from history
    // every read. LP today is not: it is the live rank minus where the day
    // started, so it moves the instant the game does. The two then disagree on
    // screen, and "+30 LP today" beside "no games yet" is simply wrong.
    //
    // So the end-of-game screen's game is remembered and spliced into today
    // until history publishes it. Ids climb, so "history's newest is at least
    // this" is exactly "it has landed" - at which point this is dropped and
    // the game is counted once, from history, like every other.
    static long _pendingTodayId;
    static bool _pendingTodayWin;
    static string _pendingTodayDay = "";   // the local day it belongs to

    static bool TryEogAnnounce(int port, string pw) {
      lock (_historyLock) {
        string eog = LcuGet(port, pw, "/lol-end-of-game/v1/eog-stats-block");
        if (eog == null) return false;      // 404 between games: the normal answer
        long gid; bool ranked, win; string last;
        if (!ParseEog(eog, out gid, out ranked, out win, out last)) return false;
        // A non-ranked game is not announced (the line is ranked-only) and must
        // not touch _newestGameId either: that field tracks the newest RANKED
        // game, because history never reports any other kind as newest. Aiming
        // it at an ARAM would make the next history poll see an unfamiliar id
        // and re-announce the ranked game before it.
        if (_endedGameId != 0 && gid != _endedGameId) return false;
        _endedGameId = gid;
        if (!ranked) return true;
        lock (_resultLock) {
          // Before the hold is set, not after. WriteDayFile loads first so it can
          // never blank a stored baseline, and a load AFTER assignment would read
          // the old hold straight back over the new one.
          EnsureDayLoaded();
          // Equal means already announced; smaller means the screen is still
          // showing the PREVIOUS game because this one's has not replaced it
          // yet. Both are "say nothing and look again in two seconds", and
          // both would otherwise put a game chat has already heard about - or
          // one older than that - back on screen as news.
          if (gid <= _newestGameId) return false;
          _newestGameId = gid;
          _eogAnnouncedId = gid;
          _lastLine = last;
          // Today's tally has the same news now, rather than whenever Riot gets
          // round to publishing it. Ranked only, which is all this path handles
          // and all that can move LP - the two numbers that were disagreeing.
          _pendingTodayId = gid;
          _pendingTodayWin = win;
          _pendingTodayDay = DayStamp();
          // To disk immediately. The hold used to live only in memory, so an
          // update or a crash inside the publishing window - which is minutes
          // long, and the update button restarts the app - dropped the game back
          // out of today until Riot caught up. This is the write-on-every-game
          // cost that was left on the table when the hold was added; it is one
          // small file next to a match that took half an hour.
          WriteDayFile();
          // The record reads newest-first, so this result goes on the front of
          // whatever the last history read established. History replaces the
          // whole string within the minute - starting with the same letter
          // this line just claimed, because both read the same game.
          var letters = new List<string>();
          letters.Add(win ? "W" : "L");
          if (_record.Length > 0) letters.AddRange(_record.Split(' '));
          while (letters.Count > 5) letters.RemoveAt(letters.Count - 1);
          _record = string.Join(" ", letters.ToArray());
        }
        Interlocked.Increment(ref _resultSeq);
        AppLog.Write("league: announced from the end-of-game screen (game " + gid + ")");
        TwitchChat.OnGameEnded(ChatLine());
        return true;
      }
    }

    // ------------------------------------------------------------------ loop
    public static void Start() {
      var t = new Thread(Loop);
      t.IsBackground = true;
      t.Start();
    }

    internal static bool PostGame(string phase) {
      return phase == "WaitingForStats" || phase == "PreEndOfGame" || phase == "EndOfGame";
    }

    // One bounded history schedule, independent of the fast end-screen read.
    internal sealed class PollSchedule {
      internal DateTime NextHistory = DateTime.MinValue, Ended = DateTime.MinValue;
      internal string Phase = "";
      internal int Attempt;
      bool _playing;
      static readonly int[] Offsets = { 5, 10, 20, 40, 80 };

      internal bool Observe(string phase, DateTime now) {
        if (phase == "InProgress") _playing = true;
        bool ended = _playing && PostGame(phase);
        if (ended) _playing = false;
        if (phase == "None" || phase == "Lobby" || phase == "ChampSelect") _playing = false;
        Phase = phase;
        if (ended) { Ended = now; Attempt = 0; NextHistory = now.AddSeconds(Offsets[0]); }
        return ended;
      }
      internal bool Due(DateTime now) { return now >= NextHistory; }
      internal void Read(DateTime now) {
        if (Ended != DateTime.MinValue && ++Attempt < Offsets.Length) {
          NextHistory = Ended.AddSeconds(Offsets[Attempt]);
          if (NextHistory < now.AddSeconds(5)) NextHistory = now.AddSeconds(5);
        } else Finish(now);
      }
      internal void Finish(DateTime now) { Ended = DateTime.MinValue; NextHistory = now.AddMinutes(5); }
    }

    static List<string> _historyPages = new List<string>();
    static long _historyNewestAny, _cachedNewestAny, _endedGameId;
    static string _historyDay = "";
    static DateTime _deepAt = DateTime.MinValue;

    // The live loop and the offline check use exactly the same pagination and
    // result publication. No client or clock is needed to exercise a long day.
    internal static long RefreshHistory(Func<int, string> read, DateTime now) {
      lock (_historyLock) {
        string first = read(0);
        if (first == null) return 0;
        var firstGames = TwitchEvents.NavPublic(first, "games", "games") as object[];
        if (firstGames == null) { _status = "error"; _detail = "Unexpected match history response"; return 0; }
        long newestAny = 0;
        foreach (var game in firstGames) newestAny = Math.Max(newestAny, LNav(game, "gameId"));
        // An older backend snapshot must not undo already-published results.
        if (newestAny < _historyNewestAny) return newestAny;
        long since = LocalMidnightEpochMs();
        string day = DayStamp();
        var pages = new List<string>();
        pages.Add(first);
        bool complete = !MayHoldMoreOfToday(first, since);
        bool exhausted = !PageIsFull(first);
        bool reuse = newestAny == _cachedNewestAny && day == _historyDay
                  && (now - _deepAt).TotalSeconds < 300;
        if (reuse) {
          for (int i = 1; i < _historyPages.Count; i++) pages.Add(_historyPages[i]);
          string tail = pages[pages.Count - 1];
          complete = !MayHoldMoreOfToday(tail, since);
          exhausted = !PageIsFull(tail);
        } else {
          for (int p = 1; p < HistoryPagesMax && !exhausted
               && (!complete || RankedIn(pages) < RecordLength); p++) {
            string more = read(p);
            if (more == null || TwitchEvents.NavPublic(more, "games", "games") as object[] == null) break;
            int before = MergeGames(pages).Count;
            pages.Add(more);
            // A deeper page that brings no game we have not already seen is
            // the end of what the client will hand over - it can answer a
            // begIndex past its own limit with the same recent games again.
            // Without this the walk spent all ten pages re-reading one page
            // and, never reaching five solo/duo games, never published the
            // record at all.
            if (MergeGames(pages).Count == before) { complete = true; exhausted = true; break; }
            complete = complete || !MayHoldMoreOfToday(more, since);
            exhausted = !PageIsFull(more);
          }
        }
        // Failed deeper reads get another chance on the next scheduled pass.
        // Reaching the deliberate page cap is cacheable too: repeating the same
        // 200 games cannot make an incomplete answer more complete.
        bool recordComplete = exhausted || RankedIn(pages) >= RecordLength;
        if (complete && recordComplete || pages.Count == HistoryPagesMax) {
          _historyPages = pages; _cachedNewestAny = newestAny; _historyDay = day; _deepAt = now;
        }
        string record, last, at; long rankedId;
        bool hasRanked = ParseHistoryPages(pages, out record, out last, out rankedId, out at);
        string today; int[] wins, losses;
        if (!ParseTodayPages(pages, since, out today, out wins, out losses)) return 0;
        bool announce, published = false;
        lock (_resultLock) {
          EnsureDayLoaded();
          announce = hasRanked && _newestGameId != 0 && rankedId > _newestGameId;
          // A short record (fewer than five solo/duo games within reach, or a
          // deeper page that failed) is still the truth about the games it
          // covers. Holding out for five left the line at whatever the
          // end-of-game screen last pushed - "past 1 ranked: W" on a day the
          // overlay rightly counted three - once flex stopped filling the gap.
          // Only a full walk may shorten what is already there, so one failed
          // page cannot trim a good five back down to two.
          int haveLen = _record.Length == 0 ? 0 : _record.Split(' ').Length;
          int newLen = record.Length == 0 ? 0 : record.Split(' ').Length;
          if (hasRanked && rankedId >= _newestGameId && (recordComplete || newLen >= haveLen)) {
            _record = record; _lastLine = last; _newestGameId = rankedId; _newestAt = at;
            published = true;
          }
          if (_pendingTodayId != 0) {
            if (newestAny >= _pendingTodayId || _pendingTodayDay != day) {
              _pendingTodayId = 0; WriteDayFile();
            } else {
              today = SpliceToday(today, _pendingTodayWin);
              if (_pendingTodayWin) wins[0]++; else losses[0]++;
            }
          }
          if (complete) {
            _todayJson = today; _todayWinsB = wins; _todayLossesB = losses;
            _todayPages = pages.Count;
          }
          _historyNewestAny = newestAny;
        }
        _status = "live";
        _detail = complete && recordComplete ? "" : "History is incomplete; keeping the last complete totals";
        // Announce exactly when the new game was taken in. Publishing moves
        // _newestGameId on, so a game published here but not announced would
        // never be announced at all; one held back stays new for the next pass.
        if (announce && published) {
          Interlocked.Increment(ref _resultSeq);
          TwitchChat.OnGameEnded(ChatLine());
        }
        return newestAny;
      }
    }

    static void Loop() {
      var schedule = new PollSchedule();
      int eogTries = 0;
      bool awaitingHistory = false;
      long playingId = 0, beforeGame = 0;
      string account = "";
      while (true) {
        try {
          bool active = _enabled
            || DateTime.UtcNow.Ticks < Interlocked.Read(ref _wantedUntilTicks);
          if (!active) {
            _status = "off"; _detail = "";
            schedule = new PollSchedule(); eogTries = 0; playingId = 0; awaitingHistory = false;
            Thread.Sleep(2000); continue;
          }
          int port; string pw;
          if (!FindLockfile(out port, out pw)) {
            _status = "no-client";
            _detail = _clientSeen ? "Point the Chat bot tab at the League install folder"
                                  : "the League client is not running on this PC";
            schedule = new PollSchedule(); eogTries = 0; playingId = 0; awaitingHistory = false;
            Thread.Sleep(10000); continue;
          }
          string ph = LcuGet(port, pw, "/lol-gameflow/v1/gameflow-phase");
          if (ph == null) {
            _status = "no-client"; _detail = _lastHttpError;
            Thread.Sleep(10000); continue;
          }
          ph = ph.Trim().Trim('"');
          // Re-read identity periodically too: a client can switch accounts
          // without this process or its TCP listener restarting.
          if (_puuid.Length == 0 || schedule.Due(DateTime.UtcNow)) RefreshIdentity(port, pw, false);
          if (account != _puuid) {
            account = _puuid; schedule = new PollSchedule(); eogTries = 0; playingId = 0; awaitingHistory = false;
          }
          if (ph == "InProgress" && schedule.Phase != "InProgress" && schedule.Phase != "Reconnect") {
            string session = LcuGet(port, pw, "/lol-gameflow/v1/session");
            playingId = session == null ? 0 : LNav(TwitchEvents.NavPublic(session, "gameData"), "gameId");
            beforeGame = _historyNewestAny;
          }
          bool ended = schedule.Observe(ph, DateTime.UtcNow);
          if (ended) {
            awaitingHistory = true;
            _endedGameId = playingId; eogTries = 15;
            AppLog.Write("league: game ended (phase -> " + ph + ")");
          }
          if (eogTries > 0) {
            eogTries--;
            if (TryEogAnnounce(port, pw)) eogTries = 0;
          }
          if (schedule.Due(DateTime.UtcNow)) {
            // Stamp attempts, including failures and empty/non-ranked history.
            // None of those may turn the idle loop into a request chase.
            schedule.Read(DateTime.UtcNow);
            long newest = RefreshHistory(delegate(int page) { return HistoryPage(port, pw, page); }, DateTime.UtcNow);
            if (awaitingHistory
                && ((_endedGameId != 0 && newest >= _endedGameId)
                    || (_endedGameId == 0 && beforeGame != 0 && newest > beforeGame))) {
              awaitingHistory = false;
              schedule.Finish(DateTime.UtcNow);
              FetchRank();
            }
          }
          if ((DateTime.UtcNow - _rankFetchedUtc).TotalSeconds > 300 || ended) FetchRank();
        } catch (Exception ex) { _status = "error"; _detail = ex.Message; }
        int sleep = eogTries > 0 ? 2000 : schedule.Phase == "InProgress" ? 4000 : 10000;
        double untilHistory = (schedule.NextHistory - DateTime.UtcNow).TotalMilliseconds;
        if (untilHistory > 0) sleep = Math.Min(sleep, Math.Max(1000, (int)Math.Min(untilHistory, 10000)));
        Thread.Sleep(sleep);
      }
    }

    // ------------------------------------------------------------------ output
    // The one sentence both the announcer and !record say. "ranked" is in the
    // words on purpose: the line filters to ranked games, and a count that
    // quietly ignores the ARAM someone just watched needs to say what it is.
    public static string ChatLine() {
      lock (_resultLock) {
        if (_record.Length == 0) return "";
        return (_lastLine.Length > 0 ? "Last game: " + _lastLine + " - " : "")
             + "past " + _record.Split(' ').Length + " ranked: " + _record;
      }
    }

    // What !record answers when there is nothing to say yet.
    public static string CommandLine() {
      string line = ChatLine();
      if (line.Length > 0) return line;
      if (!_enabled) return "Game stats are switched off.";
      return _status == "no-client"
        ? "No ranked games tracked yet - the League client isn't running."
        : "No ranked games tracked yet this session.";
    }

    public static string StatusJson() {
      string record, last, held = ""; int pages, played = 0;
      lock (_resultLock) {
        // Also the one read that happens with no client running, which makes a
        // hold written before a restart visible instead of a thing you have to
        // take on trust until Riot publishes.
        EnsureDayLoaded();
        if (_pendingTodayId != 0)
          held = (_pendingTodayWin ? "win" : "loss") + " #" + _pendingTodayId
               + " (" + _pendingTodayDay + ")";
        record = _record; last = _lastLine; pages = _todayPages;
        // The tally, not the drawn list: the list is capped at twenty because
        // past that the form row is a barcode, and reporting its length here
        // would under-count exactly the long day this is meant to expose.
        for (int i = 0; i < 4; i++) played += _todayWinsB[i] + _todayLossesB[i];
      }
      var sb = new StringBuilder();
      sb.Append('{');
      sb.Append("\"enabled\":").Append(_enabled ? "true" : "false").Append(',');
      sb.Append("\"status\":").Append(TwitchChat.Qs(_status)).Append(',');
      sb.Append("\"detail\":").Append(TwitchChat.Qs(_detail)).Append(',');
      sb.Append("\"summoner\":").Append(TwitchChat.Qs(_summoner)).Append(',');
      sb.Append("\"record\":").Append(TwitchChat.Qs(record)).Append(',');
      sb.Append("\"last\":").Append(TwitchChat.Qs(last)).Append(',');
      string rankLine;
      lock (_resultLock) { rankLine = _rankLine; }
      sb.Append("\"rank\":").Append(TwitchChat.Qs(rankLine)).Append(',');
      // Discovery, for the bot tab: is a League process visible at all, which
      // tier reached it, and what folder the user has typed in (empty = none).
      // seen/via only refresh while the tracker is on and looking.
      // How deep the last complete read of today had to go. A day quietly
      // outgrowing one page is the condition that used to fail in silence, so
      // it is now something you can look at.
      sb.Append("\"todayPages\":").Append(pages).Append(',');
      sb.Append("\"todayGames\":").Append(played).Append(',');
      // A finished game counted in today but not yet published by Riot. Empty
      // is the normal state; anything here clears itself within the minute.
      sb.Append("\"heldGame\":").Append(TwitchChat.Qs(held)).Append(',');
      sb.Append("\"seen\":").Append(_clientSeen ? "true" : "false").Append(',');
      sb.Append("\"via\":").Append(TwitchChat.Qs(_foundVia)).Append(',');
      sb.Append("\"pathSet\":").Append(TwitchChat.Qs((Program.GetPref("leaguePath") ?? "").Trim()));
      sb.Append('}');
      return sb.ToString();
    }

    // ------------------------------------------------------------------- test
    // Canned payloads in the endpoints' real shapes, pushed through the same
    // parsers the live loop uses. The history is deliberately out of
    // chronological order, so a pass also proves the sort; game 103 is the
    // practice tool and 101/102 are aram/normals, so a pass also proves the
    // record keeps to ranked while today still counts every real mode.
    // Expected: record "W W" (ranked only: 105 and 104), newest 105, today
    // [ranked W, ranked W, normals W, aram L], rank "Emerald II - 45 LP
    // (Solo/Duo), 210W 198L this season", abs 2245.
    public static string TestParse() {
      string fixture = "{\"games\":{\"games\":["
        + FixGame("104", "1700000400000", "true",  "5",  "1", "9", "420", "CLASSIC")
        + "," + FixGame("101", "1700000100000", "false", "2", "7", "3", "450", "ARAM")
        + "," + FixGame("105", "1700000500000", "true",  "12", "3", "8", "420", "CLASSIC")
        + "," + FixGame("102", "1700000200000", "true",  "8",  "4", "6", "430", "CLASSIC")
        + "," + FixGame("103", "1700000300000", "false", "4",  "6", "2", "0",   "PRACTICETOOL")
        + "]}}";
      string record, lastLine, at; long newest;
      bool ok = ParseHistory(fixture, out record, out lastLine, out newest, out at);
      string todayJson; int[] tw, tl;
      bool tok = ParseToday(fixture, 1700000000000, out todayJson, out tw, out tl);

      // A day longer than one page. Three pages of twenty, ids counting down,
      // creation derived from the id so a game repeated across a seam really
      // is the same game. Page three reaches back past midnight, which is what
      // ends the walk. The single-page number is reported beside the walked
      // one because the gap between them IS the bug: twenty is what the
      // tracker used to see of a forty-one game day, with nothing to say so.
      const long since = 1700000000000L;
      string pg1 = FixPage(240, 20, since);     // ids 240..221, all today
      string pg2 = FixPage(221, 20, since);     // ids 221..202, 221 is the seam
      string pg3 = FixPage(201, 20, since);     // ids 201..182, crosses midnight
      var walk = new List<string>();
      walk.Add(pg1); walk.Add(pg2); walk.Add(pg3);

      string onePageJson, allPagesJson; int[] w1, l1, wA, lA;
      ParseToday(pg1, since, out onePageJson, out w1, out l1);
      ParseTodayPages(walk, since, out allPagesJson, out wA, out lA);
      int onePage = 0, allPages = 0;
      for (int i = 0; i < 4; i++) { onePage += w1[i] + l1[i]; allPages += wA[i] + lA[i]; }

      // The day-baseline decision, replayed without a client or a file. The
      // fourth case is the bug: an identity-less reading must leave the
      // baseline alone, not start a new one. The first is the upgrade path
      // (a key written under the old name is adopted, not discarded), and the
      // last is a genuine account switch, which SHOULD start over.
      const string PU = "9f3c-puuid", NM = "92explorer", TD = "2026-08-08";
      string dayVerdicts = string.Join(" ", new[] {
        DayVerdict(TD + "|" + NM, 2245, TD, PU, NM),      // old-style key: re-file
        DayVerdict(TD + "|" + PU, 2245, TD, PU, NM),      // already ours: keep
        DayVerdict("2026-08-07|" + PU, 2245, TD, PU, NM), // yesterday: start
        DayVerdict(TD + "|" + PU, 2245, TD, "", ""),      // nobody home: hands off
        DayVerdict(TD + "|" + PU, 2245, TD, "other", "someoneelse")
      });

      // An ARAM evening in front of the ranked games. Page one is twenty
      // queue-450 games, so "past 5 ranked" off one page is nothing at all -
      // and nothing was exactly what it used to say, with no hint it had been
      // cut off. The walk reaches page two and finds the five.
      string aramPage = FixPageMode(340, 20, since, "450", "ARAM");
      var recWalk = new List<string>();
      recWalk.Add(aramPage); recWalk.Add(pg1);
      string recOnePage, recWalked, rl1, rl2, ra1, ra2; long rn1, rn2;
      ParseHistory(aramPage, out recOnePage, out rl1, out rn1, out ra1);
      ParseHistoryPages(recWalk, out recWalked, out rl2, out rn2, out ra2);

      string rankFixture = "{\"queueMap\":{\"RANKED_SOLO_5x5\":{\"tier\":\"EMERALD\","
        + "\"division\":\"II\",\"leaguePoints\":45,\"wins\":210,\"losses\":198}}}";
      string tier, div, queue; int lp, wins, losses;
      bool rok = ParseRankedStats(rankFixture, out tier, out div, out lp, out wins, out losses, out queue);
      string rline = rok ? ComposeRankLine(tier, div, lp, wins, losses, queue) : "";

      // The end-of-game block, in the shape captured from a real finished
      // ranked game. Three cases worth holding still: the ordinary ranked
      // win, an ARAM (which must report NOT ranked, so the fast lane declines
      // it and leaves the ranked bookkeeping alone), and a payload with no
      // WIN stat, which must still get the result right off the teams.
      long eg1; bool eRanked1, eWin1; string eLast1;
      bool eok = ParseEog(EogFix("5614070805", "RANKED_SOLO_5x5", "\"WIN\":1,", "11", "1", "5", "100", "100"),
                          out eg1, out eRanked1, out eWin1, out eLast1);
      long eg2; bool eRanked2, eWin2; string eLast2;
      ParseEog(EogFix("5614070806", "ARAM_UNRANKED_5x5", "\"WIN\":0,", "3", "9", "12", "200", "100"),
               out eg2, out eRanked2, out eWin2, out eLast2);
      long eg3; bool eRanked3, eWin3; string eLast3;
      ParseEog(EogFix("5614070807", "RANKED_FLEX_SR", "", "7", "2", "4", "200", "200"),
               out eg3, out eRanked3, out eWin3, out eLast3);

      return "{\"ok\":" + (ok ? "true" : "false")
           + ",\"record\":" + TwitchChat.Qs(record)
           + ",\"last\":" + TwitchChat.Qs(lastLine)
           + ",\"newestGameId\":" + newest
           + ",\"eogOk\":" + (eok ? "true" : "false")
           + ",\"eogId\":" + eg1
           + ",\"eogLast\":" + TwitchChat.Qs(eLast1)
           + ",\"eogRanked\":" + (eRanked1 ? "true" : "false")
           + ",\"eogAramIsRanked\":" + (eRanked2 ? "true" : "false")
           + ",\"eogNoWinKeyWon\":" + (eWin3 ? "true" : "false")
           + ",\"eogFlexIsRanked\":" + (eRanked3 ? "true" : "false")
           + ",\"todayOk\":" + (tok ? "true" : "false")
           + ",\"today\":" + todayJson
           // The hold that keeps a just-finished game in today's tally while
           // Riot takes its time publishing it to match history.
           + ",\"spliceIntoEmpty\":" + SpliceToday("[]", true)
           + ",\"spliceIntoList\":" + SpliceToday(todayJson, false)
           + ",\"tallies\":\"ranked " + tw[0] + "W " + tl[0] + "L, normals " + tw[1] + "W " + tl[1]
           + "L, aram " + tw[2] + "W " + tl[2] + "L, other " + tw[3] + "W " + tl[3] + "L\""
           + ",\"rankOk\":" + (rok ? "true" : "false")
           + ",\"rankLine\":" + TwitchChat.Qs(rline)
           + ",\"absLp\":" + AbsoluteLp(tier, div, lp)
           // The !ranks tags, apex included - the branch no Gold account can
           // reach by playing.
           + ",\"rankTags\":" + TwitchChat.Qs(LobbyRanks.TagFixtures())
           + ",\"rankTagsExpected\":\"E3 G1 I1 M342 GM721 C1204 M0 UR\""
           // Withheld identities: null, empty and all-zero are hidden, a real
           // puuid is not. The last one must stay "x" or every seat goes blank.
           + ",\"hiddenSeats\":" + TwitchChat.Qs(LobbyRanks.HiddenFixtures())
           + ",\"hiddenSeatsExpected\":\"_ _ _ x\""
           // Five lanes whatever arrives, in top/jg/mid/adc/sup order.
           + ",\"laneLayout\":" + TwitchChat.Qs(LobbyRanks.LayoutFixtures())
           // The last one is the contradictory case, and it reads oddly on
           // purpose: two players both stating MID, so the first keeps it and
           // the second is seated in the earliest lane nobody claimed.
           + ",\"laneLayoutExpected\":\"G2 D4 P1 M675 E1 | _ M565 _ M634 _"
           + " | S3 B1 UR _ _ | GM858 _ C1204 _ _\""
           // Walking a day that outgrew one page: 20 seen before, 41 now, and
           // 41 rather than 42 is the seam duplicate being counted once.
           + ",\"todayOnePage\":" + onePage
           + ",\"todayAllPages\":" + allPages
           + ",\"todayPagesExpected\":\"one 20, all 41\""
           + ",\"walkStops\":\"" + (MayHoldMoreOfToday(pg1, since) ? "go" : "stop")
           + " " + (MayHoldMoreOfToday(pg2, since) ? "go" : "stop")
           + " " + (MayHoldMoreOfToday(pg3, since) ? "go" : "stop") + "\""
           + ",\"walkStopsExpected\":\"go go stop\""
           + ",\"dayVerdicts\":" + TwitchChat.Qs(dayVerdicts)
           + ",\"dayVerdictsExpected\":\"refile keep start anonymous start\""
           // The record reaching past one page: page one here is twenty
           // ARAMs, so the old single-page read found no ranked games at all
           // and the walk finds all five on page two.
           + ",\"recordOnePage\":" + TwitchChat.Qs(recOnePage)
           + ",\"recordWalked\":" + TwitchChat.Qs(recWalked)
           + ",\"recordExpected\":\"one '', walked 'W W W W W'\""
           + ",\"expected\":\"record W W (ranked only), newest 105, today ranked W/ranked W/normals W/aram L, abs 2245"
           + "; eog Victory (11/1/5) ranked, aram not ranked, no-WIN-key won\"}";
    }

    // The end-of-game payload, reduced to the fields ParseEog reads.
    // winningTeam is given separately from the WIN stat on purpose: that is
    // what lets a fixture leave WIN out and check the teams fallback.
    // One page of match history, newest first, ids counting down from firstId.
    // gameCreation is derived from the id - (id - 200) seconds after midnight -
    // so the same id is the same game on both sides of a page seam, and the
    // ids below 200 fall before it, which is what stops the walk.
    static string FixPage(int firstId, int count, long midnightMs) {
      return FixPageMode(firstId, count, midnightMs, "420", "CLASSIC");
    }

    static string FixPageMode(int firstId, int count, long midnightMs, string queue, string mode) {
      var sb = new StringBuilder("{\"games\":{\"games\":[");
      for (int i = 0; i < count; i++) {
        int id = firstId - i;
        if (i > 0) sb.Append(',');
        sb.Append(FixGame(id.ToString(), (midnightMs + (id - 200) * 1000L).ToString(),
                          "true", "1", "2", "3", queue, mode));
      }
      return sb.Append("]}}").ToString();
    }

    static string EogFix(string id, string queue, string winStat, string k, string d, string a,
                         string myTeam, string winningTeam) {
      return "{\"gameId\":" + id + ",\"queueType\":\"" + queue + "\","
           + "\"localPlayer\":{\"teamId\":" + myTeam + ",\"stats\":{" + winStat
           + "\"CHAMPIONS_KILLED\":" + k + ",\"NUM_DEATHS\":" + d + ",\"ASSISTS\":" + a + "}},"
           + "\"teams\":[{\"teamId\":100,\"isWinningTeam\":" + (winningTeam == "100" ? "true" : "false") + "},"
           + "{\"teamId\":200,\"isWinningTeam\":" + (winningTeam == "200" ? "true" : "false") + "}]}";
    }

    const string FixTemplate = "{{\"gameId\":{0},\"gameCreation\":{1},"
      + "\"queueId\":{6},\"gameMode\":\"{7}\",\"gameType\":\"MATCHED_GAME\","
      + "\"participants\":[{{\"stats\":{{\"win\":{2},\"kills\":{3},\"deaths\":{4},\"assists\":{5}}}}}]}}";

    static string FixGame(string id, string created, string win, string k, string d, string a,
                          string queueId, string mode) {
      return string.Format(FixTemplate, id, created, win, k, d, a, queueId, mode);
    }
  }
}
