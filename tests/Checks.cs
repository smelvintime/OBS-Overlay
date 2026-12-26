// Offline regression check: build.ps1 -Check. No application startup, saved
// settings, League process, Twitch connection, or third-party test framework.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

namespace NowPlaying {
  static class Checks {
    static int _checks;
    const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    static void Equal(object actual, object expected, string label) {
      if (Convert.ToString(actual) != Convert.ToString(expected))
        throw new Exception(label + ": expected " + expected + ", got " + actual);
      _checks++;
    }
    static void Set(Type type, string name, object value) { type.GetField(name, Flags).SetValue(null, value); }
    static object Get(Type type, string name) { return type.GetField(name, Flags).GetValue(null); }
    static object Call(Type type, string name, params object[] args) {
      foreach (var method in type.GetMethods(Flags))
        if (method.Name == name && method.GetParameters().Length == args.Length) return method.Invoke(null, args);
      throw new Exception("Missing method " + name);
    }
    static object Field(object json, params string[] path) { return TwitchEvents.Nav(json, path); }
    static object Json(string json) { return TwitchEvents.NavPublic(json); }

    static int Main() {
      try {
        Set(typeof(LeagueStats), "_dayLoaded", true); // fixtures never touch the user's day file
        ParserChecks(); ScheduleChecks(); HistoryChecks(); TransportAndRosterChecks(); HeaderChecks(); EqualiserChecks();
        ProChecks(); Mp3Checks();
        Console.WriteLine(_checks + " checks passed (offline; no app startup or user settings writes).");
        return 0;
      } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    static void ParserChecks() {
      object league = Json(LeagueStats.TestParse());
      foreach (string key in new[] { "ok", "eogOk", "eogRanked", "eogNoWinKeyWon", "todayOk", "rankOk" })
        Equal(Field(league, key), true, key);
      Equal(Field(league, "record"), "W W", "ranked record");
      Equal(Field(league, "newestGameId"), 105, "newest ranked");
      Equal(Field(league, "eogAramIsRanked"), false, "ARAM end screen");
      Equal(Field(league, "eogFlexIsRanked"), false, "flex end screen");
      Equal(Field(league, "absLp"), 2245, "absolute LP");
      foreach (string key in new[] { "rankTags", "hiddenSeats", "laneLayout", "walkStops", "dayVerdicts" })
        Equal(Field(league, key), Field(league, key + "Expected"), key);
      Equal(Field(league, "todayOnePage"), 20, "single page tally");
      Equal(Field(league, "todayAllPages"), 41, "deduplicated pages");
      Equal(Field(league, "recordWalked"), "W W W W W", "deep record");
      object ghosts = Json(GhostWatch.TestMatch());
      Equal(((object[])Field(ghosts, "hits")).Length, 4, "ghost matches");
      Equal(Field(ghosts, "norm"), Field(ghosts, "normExpected"), "ghost normalization");
      Equal(Field(ghosts, "variants"), Field(ghosts, "variantsExpected"), "ghost variants");
      Equal(BotCommands.WinrateText(210, 198), "51% | 210-198", "!wr line");
      Equal(BotCommands.WinrateText(51, 51), "50% | 51-51", "!wr even");
      Equal(BotCommands.WinrateText(0, 0), "No ranked games yet this season.", "!wr with nothing played");
      Equal(BotCommands.BackPhrase("smelvintime", "how back are we?"), true, "restart phrase");
      Equal(BotCommands.BackPhrase("smelvintime", "How back are we?"), true, "restart phrase, capital H");
      Equal(BotCommands.BackPhrase("smelvintime", "How Back are we?"), false, "restart phrase is exact past the H");
      Equal(BotCommands.BackPhrase("smelvintime", "!restartoverlay"), false, "old restart command retired");
      Equal(BotCommands.BackPhrase("someoneelse", "how back are we?"), false, "restart phrase from anyone else");
      Equal(LeagueStats.OpggLiveUrl("twtvAlexsZed#Zed"),
            "https://op.gg/lol/summoners/na/twtvAlexsZed-Zed/ingame", "!livegame link");
      Equal(LeagueStats.OpggLiveUrl("Hide on bush#KR1"),
            "https://op.gg/lol/summoners/na/Hide%20on%20bush-KR1/ingame", "!livegame link with spaces");
      Equal(BotCommands.OwnerBit("smelvintime", "Type 1 if you think we win"), "1", "type 1 if");
      Equal(BotCommands.OwnerBit("smelvintime", "type W if"), "W", "type W if, lowercase, nothing after");
      Equal(BotCommands.OwnerBit("smelvintime", "type 1 in chat"), null, "no if, no reply");
      Equal(BotCommands.OwnerBit("someoneelse", "Type 1 if you agree"), null, "type 1 if from anyone else");
      Type prog = typeof(Program);
      Equal(Call(prog, "IsNonMusic", "Riot Client", "Riot Client"), true, "Riot Client session ignored");
      Equal(Call(prog, "IsNonMusic", "RiotClientServices.exe", ""), true, "Riot app id ignored");
      Equal(Call(prog, "IsNonMusic", "RiotClientUx.exe", "Riot Client"), true, "every Riot Client window ignored");
      Equal(Call(prog, "IsNonMusic", "com.squirrel.Discord.Discord", "Discord"), true, "app announcing itself ignored");
      Equal(Call(prog, "IsNonMusic", "Chrome", "VALORANT"), false, "YouTube video titled VALORANT still plays");
      Equal(Call(prog, "IsNonMusic", "Chrome", "Riot Client update explained"), false, "YouTube video about the Riot Client still plays");
      Equal(Call(prog, "IsNonMusic", "MSEdge", "Lofi hip hop radio - beats to relax/study to"), false, "Edge YouTube title");
      Equal(Call(prog, "IsNonMusic", "308046B0AF4A39CB", "Never Gonna Give You Up"), false, "Firefox YouTube title");
      Equal(Call(prog, "IsNonMusic", "Spotify.exe", "Riot"), false, "a song called Riot still plays");
      Equal(Call(prog, "IsNonMusic", "Spotify.exe", "Bohemian Rhapsody"), false, "ordinary song");
      Equal(Call(prog, "IsNonMusic", "", ""), false, "empty session is not a launcher");
      Equal(Call(prog, "IsNonMusic", "Chrome", "League of Legends - Worlds 2026 anthem"), false, "anthem upload still plays");
      string text = "quote\" slash\\ newline\n\r\t\u0001 \ud83c\udfb5";
      Equal(Json((string)Call(typeof(Program), "Q", text)), text, "JSON escaping");
      Equal(Call(typeof(Program), "Q", new object[] { null }), "\"\"", "null JSON convention");
    }

    static void ScheduleChecks() {
      DateTime start = DateTime.UtcNow;
      var schedule = new LeagueStats.PollSchedule();
      schedule.Observe("InProgress", start);
      Equal(schedule.Observe("Reconnect", start), false, "reconnect is not game end");
      Equal(schedule.Observe("PreEndOfGame", start), true, "end after reconnect");
      Equal(schedule.Observe("EndOfGame", start), false, "one chase per transition");
      schedule.Observe("Reconnect", start);
      Equal(schedule.Observe("EndOfGame", start), false, "post-game reconnect does not restart chase");
      int reads = 0;
      for (int seconds = 0; seconds <= 90; seconds++) {
        DateTime now = start.AddSeconds(seconds);
        if (schedule.Due(now)) { reads++; schedule.Read(now); }
      }
      Equal(reads, 5, "bounded history chase");
      Equal(schedule.Due(start.AddSeconds(100)), false, "no extra chase after budget");
      schedule = new LeagueStats.PollSchedule();
      schedule.Read(start);
      Equal(schedule.Due(start.AddSeconds(299)), false, "empty/failed history waits five minutes");
      Equal(schedule.Due(start.AddSeconds(300)), true, "normal refresh");
      schedule.Observe("InProgress", start);
      schedule.Observe("WaitingForStats", start);
      schedule.Finish(start.AddSeconds(5));
      Equal(schedule.Due(start.AddSeconds(80)), false, "caught up cancels chase");
    }

    static string Page(int firstId, int count, string queue) {
      long midnight = (long)Call(typeof(LeagueStats), "LocalMidnightEpochMs");
      return (string)Call(typeof(LeagueStats), "FixPageMode", firstId, count, midnight, queue,
                         queue == "450" ? "ARAM" : "CLASSIC");
    }
    static void ResetHistory() {
      foreach (string key in new[] { "_newestGameId", "_eogAnnouncedId", "_pendingTodayId", "_historyNewestAny", "_cachedNewestAny" })
        Set(typeof(LeagueStats), key, 0L);
      Set(typeof(LeagueStats), "_historyPages", new List<string>());
      Set(typeof(LeagueStats), "_historyDay", "");
      Set(typeof(LeagueStats), "_record", "");
      Set(typeof(LeagueStats), "_lastLine", "");
    }
    static void HistoryChecks() {
      ResetHistory();
      DateTime now = DateTime.UtcNow;
      int reads = 0;
      Func<int, string> read = delegate(int page) { reads++; return page == 0 ? Page(240, 20, "450") : Page(220, 5, "420"); };
      Equal(LeagueStats.RefreshHistory(read, now), 240L, "all-mode newest ID");
      Equal(reads, 2, "ARAM page does not block ranked pagination");
      Equal(Get(typeof(LeagueStats), "_record"), "W W W W W", "live orchestration ranked record");
      Equal(Get(typeof(LeagueStats), "_newestGameId"), 220L, "separate ranked ID");
      int[] w, l; LeagueStats.TodayParts(out w, out l);
      Equal(w[0] + l[0] + w[2] + l[2], 25, "all-mode day tally");
      reads = 0;
      LeagueStats.RefreshHistory(read, now.AddSeconds(5));
      Equal(reads, 1, "unchanged history reuses old pages");
      LeagueStats.RefreshHistory(delegate(int page) { return Page(239, 2, "450"); }, now.AddSeconds(10));
      Equal(Get(typeof(LeagueStats), "_historyNewestAny"), 240L, "stale history cannot rewind");

      ResetHistory(); reads = 0;
      LeagueStats.RefreshHistory(delegate(int page) { reads++; return Page(240, 2, "450"); }, now);
      LeagueStats.TodayParts(out w, out l);
      Equal(w[2] + l[2], 2, "non-ranked-only account tally");
      Equal(LeagueStats.Status, "live", "non-ranked history is valid");
      Equal(reads, 1, "short non-ranked page stops");
      ResetHistory();
      LeagueStats.RefreshHistory(delegate(int page) { return Page(240, 3, "440"); }, now);
      LeagueStats.TodayParts(out w, out l);
      Equal(w[0] + l[0] + w[1] + l[1] + w[2] + l[2] + w[3] + l[3], 0, "flex never counts");
      ResetHistory();
      LeagueStats.RefreshHistory(delegate(int page) { return "{\"games\":{\"games\":[]}}"; }, now);
      Equal(LeagueStats.Status, "live", "empty account is valid");
      LeagueStats.TodayParts(out w, out l);
      Equal(w[0] + w[2] + l[0] + l[2], 0, "empty tally");

      ResetHistory(); reads = 0;
      LeagueStats.RefreshHistory(delegate(int page) { reads++; return page == 0 ? Page(240, 20, "450") : null; }, now);
      Equal(Get(typeof(LeagueStats), "_historyDay"), "", "failed deep read is not cached");
      reads = 0;
      LeagueStats.RefreshHistory(read, now.AddSeconds(10));
      Equal(reads, 2, "failed deep read retried on scheduled pass");
      Set(typeof(LeagueStats), "_newestGameId", 241L); // result arrived before history
      Set(typeof(LeagueStats), "_record", "fresh end-screen result");
      LeagueStats.RefreshHistory(read, now.AddSeconds(20));
      Equal(Get(typeof(LeagueStats), "_record"), "fresh end-screen result", "history does not undo end-screen result");
      // Under five solo/duo games within reach - the normal case since flex
      // stopped counting - must still publish what there is.
      string mixed = Page(240, 3, "420");
      mixed = mixed.Substring(0, mixed.Length - 3) + "," + Page(237, 17, "450").Substring("{\"games\":{\"games\":[".Length);
      ResetHistory(); reads = 0;
      LeagueStats.RefreshHistory(delegate(int page) { reads++; return mixed; }, now);
      Equal(Get(typeof(LeagueStats), "_record"), "W W W", "short solo/duo record published when deeper pages repeat");
      Equal(reads, 2, "a repeated page ends the walk");
      ResetHistory();
      Set(typeof(LeagueStats), "_record", "W");      // the end-of-game screen's one letter
      LeagueStats.RefreshHistory(delegate(int page) { return page == 0 ? mixed : null; }, now);
      Equal(Get(typeof(LeagueStats), "_record"), "W W W", "short record replaces the end-screen stub after a failed deep read");
      Set(typeof(LeagueStats), "_record", "W L W L W");
      Set(typeof(LeagueStats), "_historyNewestAny", 0L);
      LeagueStats.RefreshHistory(delegate(int page) { return page == 0 ? mixed : null; }, now);
      Equal(Get(typeof(LeagueStats), "_record"), "W L W L W", "a failed deep read never trims a longer record");
      // A game the end-of-game screen missed, found by a walk whose deeper page
      // failed: once published it must be announced, or it never will be.
      ResetHistory();
      Set(typeof(LeagueStats), "_newestGameId", 200L);
      long seq = LeagueStats.ResultSeq;
      LeagueStats.RefreshHistory(delegate(int page) { return page == 0 ? mixed : null; }, now);
      Equal(Get(typeof(LeagueStats), "_record"), "W W W", "missed game published from a short walk");
      Equal(LeagueStats.ResultSeq - seq, 1L, "missed game announced from a short walk");

      ResetHistory(); reads = 0;
      Func<int, string> capped = delegate(int page) { reads++; return Page(1000 - page * 20, 20, "450"); };
      LeagueStats.RefreshHistory(capped, now);
      Equal(reads, 10, "history walk is capped");
      reads = 0;
      LeagueStats.RefreshHistory(capped, now.AddSeconds(5));
      Equal(reads, 1, "unchanged capped history does not repeat deep walk");
    }

    // Ephemeral certificate and loopback mock. No certificate store changes.
    sealed class Client : IDisposable {
      internal readonly TcpListener Listener = new TcpListener(IPAddress.Loopback, 0);
      internal volatile string Phase = "InProgress";
      internal volatile int Game = 10, Requests, Sessions, Ranks;
      internal string Identity = "self";
      readonly X509Certificate2 _certificate;
      readonly Thread _thread;
      internal readonly List<string> Errors = new List<string>();
      internal int Port { get { return ((IPEndPoint)Listener.LocalEndpoint).Port; } }
      internal Client() {
        using (RSA rsa = RSA.Create(2048)) {
          var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
          using (var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)))
            _certificate = new X509Certificate2(cert.Export(X509ContentType.Pfx), "", X509KeyStorageFlags.DefaultKeySet);
        }
        Listener.Start(); _thread = new Thread(Serve); _thread.IsBackground = true; _thread.Start();
      }
      void Serve() {
        while (true) {
          TcpClient client;
          try { client = Listener.AcceptTcpClient(); } catch (SocketException) { return; }
          using (client) using (var ssl = new SslStream(client.GetStream())) {
            try {
              ssl.ReadTimeout = ssl.WriteTimeout = 5000;
              ssl.AuthenticateAsServer(_certificate, false, SslProtocols.Tls12, false);
              var request = new StringBuilder();
              while (!request.ToString().EndsWith("\r\n\r\n")) { int b = ssl.ReadByte(); if (b < 0) break; request.Append((char)b); }
              string path = request.ToString().Split(' ')[1]; Requests++;
              string body = "{}";
              if (path.EndsWith("gameflow-phase")) body = TwitchChat.Qs(Phase);
              if (path == "/lol-gameflow/v1/session") { Sessions++; body = Roster(); }
              if (path == "/lol-summoner/v1/current-summoner") body = "{\"puuid\":\"" + Identity + "\",\"gameName\":\"Self\"}";
              if (path.StartsWith("/lol-ranked/")) { Ranks++; body = "{\"queues\":[]}"; }
              byte[] bytes = Encoding.UTF8.GetBytes(body);
              byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n");
              ssl.Write(head, 0, head.Length); ssl.Write(bytes, 0, bytes.Length); ssl.Flush();
            } catch (Exception ex) { lock (Errors) Errors.Add(ex.Message); }
          }
        }
      }
      string Roster() {
        var sides = new string[2];
        for (int side = 0; side < 2; side++) {
          var players = new List<string>();
          for (int i = 0; i < 5; i++) {
            string id = side == 0 && i == 0 ? Identity : "player" + side + i;
            players.Add("{\"puuid\":\"" + id + "\",\"gameName\":\"name" + side + i + "\",\"tagLine\":\"T" + side + i + "\"}");
          }
          sides[side] = "[" + string.Join(",", players.ToArray()) + "]";
        }
        return "{\"gameData\":{\"gameId\":" + Game + ",\"teamOne\":" + sides[0] + ",\"teamTwo\":" + sides[1] + "}}";
      }
      public void Dispose() { Listener.Stop(); _thread.Join(6000); _certificate.Dispose(); }
    }

    static void TransportAndRosterChecks() {
      using (var client = new Client()) {
        string phase = LeagueStats.LcuGet(client.Port, "test", "/lol-gameflow/v1/gameflow-phase");
        if (phase == null) throw new Exception("Mock handshake: " + Get(typeof(LeagueStats), "_lastHttpError")
          + " / " + string.Join("; ", client.Errors.ToArray()));
        LeagueStats.LcuGet(client.Port, "test", "/lol-gameflow/v1/gameflow-phase");
        Equal(client.Requests, 1, "phase reads coalesced");
        Call(typeof(LobbyRanks), "EnsureGameRoster", client.Port, "test", false);
        Equal(client.Sessions, 1, "first roster read");
        Equal(client.Ranks, 0, "ghost names do not fetch ranks");
        Call(typeof(LobbyRanks), "EnsureGameRoster", client.Port, "test", false);
        Equal(client.Sessions, 1, "complete roster reused");
        var readers = new Thread[2];
        Exception error = null;
        for (int i = 0; i < readers.Length; i++) {
          readers[i] = new Thread(delegate() {
            try { Call(typeof(LobbyRanks), "EnsureGameRoster", client.Port, "test", true); }
            catch (Exception ex) { error = ex; }
          }); readers[i].Start();
        }
        foreach (var thread in readers) if (!thread.Join(10000)) throw new Exception("Roster deadlock");
        if (error != null) throw error;
        Equal(client.Sessions, 1, "rank readers reuse verified roster");
        Equal(client.Ranks, 10, "concurrent rank readers share one build");
        client.Phase = "EndOfGame";
        Set(typeof(LeagueStats), "_phaseAtTicks", 0L);
        LeagueStats.LcuGet(client.Port, "test", "/lol-gameflow/v1/gameflow-phase");
        // A long observation gap forces match verification, then the final snapshot holds.
        Call(typeof(LobbyRanks), "EnsureGameRoster", client.Port, "test", false);
        int finalSessions = client.Sessions;
        Call(typeof(LobbyRanks), "EnsureGameRoster", client.Port, "test", false);
        Equal(client.Sessions, finalSessions, "post-game snapshot reused");
        client.Phase = "InProgress"; client.Game = 11;
        Set(typeof(LeagueStats), "_phaseAtTicks", 0L);
        LeagueStats.LcuGet(client.Port, "test", "/lol-gameflow/v1/gameflow-phase");
        Call(typeof(LobbyRanks), "EnsureGameRoster", client.Port, "test", false);
        Equal(Get(typeof(LobbyRanks), "_gameId"), 11L, "next game invalidates roster");
        // !pros sees the nine other players, sides known, Riot IDs whole.
        var playersFrom = typeof(LobbyRanks).GetMethod("PlayersFrom", Flags);
        var outs = new object[] { client.Port, "test", 0L, null, false, null };
        Equal(playersFrom.Invoke(null, outs), true, "pro roster read: " + outs[5]);
        var seated = (List<LobbyRanks.Player>)outs[3];
        Equal(seated.Count, 9, "pro roster leaves the streamer out");
        Equal(seated.FindAll(p => p.Ally).Count, 4, "pro roster allies");
        Equal(seated[0].RiotId, "name01#T01", "pro roster Riot ID with tag");
        Equal(outs[2], 11L, "pro roster game");
        Call(typeof(LeagueStats), "RefreshIdentity", client.Port, "test", false);
        Set(typeof(LeagueStats), "_newestGameId", 999L);
        client.Identity = "other";
        Call(typeof(LeagueStats), "RefreshIdentity", client.Port, "test", false);
        Equal(Get(typeof(LeagueStats), "_newestGameId"), 0L, "account change clears ranked cursor");
        Equal(Get(typeof(LeagueStats), "_historyNewestAny"), 0L, "account change clears all-mode cursor");
        Set(typeof(LeagueStats), "_phaseNow", "InProgress");
        Set(typeof(LeagueStats), "_phaseAtTicks", DateTime.UtcNow.Ticks);
        Equal(LeagueStats.BusyWithGame(), true, "fresh match defers automatic updates");
        Set(typeof(LeagueStats), "_phaseAtTicks", DateTime.UtcNow.AddMinutes(-2).Ticks);
        Equal(LeagueStats.BusyWithGame(), false, "stale phase cannot defer updates forever");
        Equal(client.Errors.Count, 0, "mock transport errors");
      }
    }

    // The live equaliser's two ways of dying silently: a sample that is not a
    // finite number reaching the analyser, and analyser state that already is
    // not one. Either used to park every bar at the floor until a restart.
    static void EqualiserChecks() {
      Type a = typeof(AudioSpectrum);
      int f32 = (int)Get(a, "KindF32"), i32 = (int)Get(a, "KindI32"), i24 = (int)Get(a, "KindI24"), i16 = (int)Get(a, "KindI16");
      Equal(Call(a, "Sample", BitConverter.GetBytes(float.NaN), 0, f32), 0f, "NaN sample is silence");
      Equal(Call(a, "Sample", BitConverter.GetBytes(float.PositiveInfinity), 0, f32), 1f, "infinite sample is clamped");
      Equal(Call(a, "Sample", BitConverter.GetBytes(0.5f), 0, f32), 0.5f, "float sample");
      // -1 as a 32-bit integer is 0xFFFFFFFF: a NaN if misread as float.
      Equal(Math.Abs((float)Call(a, "Sample", BitConverter.GetBytes(-1), 0, i32)) < 1e-6f, true, "int32 sample is not misread as float");
      Equal(Call(a, "Sample", BitConverter.GetBytes(int.MinValue), 0, i32), -1f, "int32 full scale");
      Equal(Call(a, "Sample", new byte[] { 0, 0, 0x40 }, 0, i24), 0.5f, "24-bit sample");
      Equal(Call(a, "Sample", BitConverter.GetBytes((short)-16384), 0, i16), -0.5f, "16-bit sample");

      // Poisoned state heals on the next frame instead of sticking forever.
      Set(a, "_agc", double.NaN);
      ((double[])Get(a, "_smoothed"))[3] = double.NaN;
      ((double[])Get(a, "_ref"))[5] = double.PositiveInfinity;
      Call(a, "Compute");
      Equal(double.IsNaN((double)Get(a, "_agc")), false, "gain recovers from NaN");
      Equal(double.IsNaN(((double[])Get(a, "_smoothed"))[3]), false, "band smoothing recovers from NaN");
      Equal(double.IsInfinity(((double[])Get(a, "_ref"))[5]), false, "band reference recovers from infinity");

      // And it still moves afterwards: a loud tone lights its band up.
      var ring = (float[])Get(a, "_ring");
      for (int i = 0; i < ring.Length; i++) ring[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * i / 48000.0));
      int[] bands = null;
      for (int k = 0; k < 10; k++) bands = (int[])Call(a, "Compute");
      int top = 0;
      foreach (int v in bands) if (v > top) top = v;
      Equal(top > 50, true, "a tone after recovery moves the bars");
      Array.Clear(ring, 0, ring.Length);
    }

    // !pros names a real person in front of the whole chat, so every rule
    // that keeps a stranger from being called a pro has a fixture here:
    // the tag is part of the account, a TTV tag only strips at a word
    // boundary, only League streams count, a live channel two players could
    // both be is nobody's, and an enemy's stream is not linked mid-game.
    static LobbyRanks.Player Seat(bool ally, string puuid, string riotId) {
      return new LobbyRanks.Player { Ally = ally, Puuid = puuid, RiotId = riotId };
    }
    static string Logins(string riotId) { return string.Join(",", ProWatch.TwitchLogins(riotId).ToArray()); }

    static void ProChecks() {
      Equal(ProWatch.Key("  Concrete Jungle # USA "), "concrete jungle#usa", "pro list key");
      Equal(Logins("TTV Some Streamer#NA1"), "ttvsomestreamer,ttv_some_streamer,somestreamer,some_streamer", "TTV tag as a word");
      Equal(Logins("SomeStreamerTTV#NA1"), "somestreamerttv,somestreamer", "trailing TTV tag");
      Equal(Logins("ttvSome#NA1"), "ttvsome,some", "TTV tag at a case boundary");
      Equal(Logins("ttvalentine#NA1"), "ttvalentine", "ttv inside a word is not a tag");
      Equal(Logins("Dark  Slayer#NA1"), "darkslayer,dark_slayer", "double space");
      Equal(Logins("Bob#NA1"), "", "too short for a Twitch login");
      Equal(Logins("하이용#1015"), "", "no Twitch spelling for Hangul");

      var live = ProWatch.LiveInLeague("{\"data\":["
        + "{\"user_login\":\"somestreamer\",\"user_name\":\"SomeStreamer\",\"game_id\":\"21779\",\"type\":\"live\"},"
        + "{\"user_login\":\"viper\",\"user_name\":\"Viper\",\"game_id\":\"21779\",\"type\":\"live\"},"
        + "{\"user_login\":\"darkslayer\",\"user_name\":\"DarkSlayer\",\"game_id\":\"21779\",\"type\":\"live\"},"
        + "{\"user_login\":\"jazzhands\",\"user_name\":\"JazzHands\",\"game_id\":\"509658\",\"type\":\"live\"}]}");
      Equal(live.Count, 3, "only League streams count");

      var list = ProWatch.ParseList("{\"pros\":["
        + "{\"name\":\"Canyon\",\"team\":\"Gen.G\",\"role\":\"Jungle\",\"accounts\":[\"Concrete jungle#USA\",\"NoTag\"]},"
        + "{\"name\":\"V1per\",\"team\":\"\",\"role\":\"Top\",\"twitch\":\"Viper\",\"accounts\":[\"never type#1998\"]}]}");
      Equal(list.Count, 2, "an account without a tag is skipped");

      // The real list built into the exe. Streamer aliases from mid.gg - a
      // name nothing like the channel is exactly what only the list catches.
      // Read straight from the resource: List() logs, and checks write nothing.
      Dictionary<string, ProWatch.Pro> real;
      using (var rs = typeof(ProWatch).Assembly.GetManifestResourceStream("pros.json"))
      using (var rd = new System.IO.StreamReader(rs, Encoding.UTF8)) real = ProWatch.ParseList(rd.ReadToEnd());
      Equal(real.ContainsKey("nicholas stewart#doug") ? real["nicholas stewart#doug"].Name + " " + real["nicholas stewart#doug"].Twitch : "",
            "Dantes dantes", "Dantes alias in the built-in list");
      Equal(real.ContainsKey("hulkhulkhulk#asdf") ? real["hulkhulkhulk#asdf"].Name : "", "Tyler1", "Tyler1 alias merged into his row");
      Equal(real.ContainsKey("s8 is so fun#na1") ? real["s8 is so fun#na1"].Twitch : "", "loltyler1", "Tyler1 channel filled in");

      var seen = new Dictionary<string, ProWatch.Pro>();
      seen["a3"] = new ProWatch.Pro { Name = "Zven", Team = "Cloud9", Role = "ADC" };
      var players = new List<LobbyRanks.Player> {
        Seat(true,  "a1", "CONCRETE JUNGLE#usa"),       // the list, whatever the case
        Seat(false, "e1", "Concrete jungle#NA1"),       // same name, other tag: a stranger
        Seat(false, "e2", "TTV Some Streamer#NA1"),     // live in League under that name
        Seat(false, "e4", "never type#1998"),           // listed, and their own channel is live
        Seat(true,  "a3", "renamed#NEW"),               // met before under another name
        Seat(false, "e5", "Dark Slayer#NA1"),           // two players who could both be
        Seat(false, "e6", "DarkSlayer#EUW"),            //   darkslayer: neither is
        Seat(false, "e7", "viper#NA1"),                 // spells a known pro's channel: not theirs
        new LobbyRanks.Player { Ally = true, Puuid = "00000000-0000-0000-0000-000000000000", Hidden = true }
      };
      Equal(string.Join(",", ProWatch.Candidates(players, list, seen).ToArray()),
            "concretejungle,concrete_jungle,ttvsomestreamer,ttv_some_streamer,somestreamer,some_streamer,viper,darkslayer,dark_slayer",
            "Twitch logins asked about");
      var learned = new Dictionary<string, ProWatch.Pro>();
      var finds = ProWatch.Resolve(players, list, seen, live, learned);
      Equal(ProWatch.Line(finds, 8, 1, false, false),
            "Pros/streamers: Us - Canyon (Gen.G Jungle), Zven (Cloud9 ADC)"
            + " | Them - SomeStreamer (live), V1per (Top, live) | 1 hidden",
            "!pros mid-game: enemy streams named, not linked");
      Equal(ProWatch.Line(finds, 8, 1, true, false),
            "Pros/streamers: Us - Canyon (Gen.G Jungle), Zven (Cloud9 ADC)"
            + " | Them - SomeStreamer (live) twitch.tv/somestreamer, V1per (Top, live) twitch.tv/viper | 1 hidden",
            "!pros after the game: links");
      Equal(ProWatch.Line(finds, 8, 1, false, true),
            "Last game: Us - Canyon (Gen.G Jungle), Zven (Cloud9 ADC)"
            + " | Them - SomeStreamer (live) twitch.tv/somestreamer, V1per (Top, live) twitch.tv/viper | 1 hidden",
            "!pros between games");
      var keys = new List<string>(learned.Keys); keys.Sort(StringComparer.Ordinal);
      Equal(string.Join(",", keys.ToArray()), "a1,a3,e2,e4", "memory learns list matches, Twitch finds, renames");
      Equal(learned["e2"].From + " " + learned["e2"].Twitch, "twitch somestreamer", "Twitch find remembered");
      Equal(learned["a3"].RiotId, "renamed#NEW", "rename refreshes the name on file");

      seen = new Dictionary<string, ProWatch.Pro>(learned);
      var offline = ProWatch.Resolve(new List<LobbyRanks.Player> { Seat(true, "e2", "Brand New Name#NA1") },
                                     new Dictionary<string, ProWatch.Pro>(), seen,
                                     new Dictionary<string, string>(), new Dictionary<string, ProWatch.Pro>());
      Equal(ProWatch.Line(offline, 1, 0, false, false), "Pros/streamers: Us - SomeStreamer (streamer)",
            "a remembered streamer, renamed and offline");
      var allyLive = ProWatch.Resolve(new List<LobbyRanks.Player> { Seat(true, "x1", "TTV Some Streamer#NA1") },
                                      new Dictionary<string, ProWatch.Pro>(), new Dictionary<string, ProWatch.Pro>(),
                                      live, new Dictionary<string, ProWatch.Pro>());
      Equal(ProWatch.Line(allyLive, 9, 0, false, false), "Pros/streamers: Us - SomeStreamer (live) twitch.tv/somestreamer",
            "own team's stream linked mid-game");
      Equal(ProWatch.Line(new List<ProWatch.Find>(), 9, 0, false, false), "No pros/streamers (9 checked).",
            "!pros with nobody found");
      Equal(ProWatch.Line(new List<ProWatch.Find>(), 8, 1, false, false), "No pros/streamers (8 checked, 1 hidden).",
            "!pros with nobody found, one hidden");
      Equal(ProWatch.Line(new List<ProWatch.Find>(), 8, 1, true, true), "Last game: no pros/streamers.",
            "!pros between games, nobody found");
      // Nine long labels still go out as one chat message, cut between names.
      var crowd = new List<ProWatch.Find>();
      for (int i = 0; i < 9; i++)
        crowd.Add(new ProWatch.Find { Ally = i < 4, Live = true, Pro = new ProWatch.Pro {
          Name = "VeryLongProName" + i, Team = "Hanwha Life Esports", Role = "Support", Twitch = "verylongchannelname" + i } });
      string crowded = ProWatch.Line(crowd, 9, 0, true, false);
      Equal(crowded.Length <= 490 && crowded.EndsWith(" ..."), true, "a full lobby fits one message (" + crowded.Length + ")");

      // The list the build embeds parses, every account carries its tag, and
      // no account is claimed by two people.
      using (var s = typeof(ProWatch).Assembly.GetManifestResourceStream("pros.json")) {
        if (s == null) throw new Exception("pros.json is not embedded in the build");
        string json = new System.IO.StreamReader(s, Encoding.UTF8).ReadToEnd();
        var embedded = ProWatch.ParseList(json);
        Equal(embedded.Count > 100, true, "embedded pro list has accounts (" + embedded.Count + ")");
        var root = (Dictionary<string, object>)Json(json);
        int accounts = 0;
        foreach (Dictionary<string, object> row in (object[])root["pros"])
          accounts += ((object[])row["accounts"]).Length;
        Equal(embedded.Count, accounts, "every listed account is tagged and listed once");
      }
    }

    static void Mp3Checks() {
      const string id = "jNQXAC9IVRw";
      foreach (string good in new[] {
          "https://www.youtube.com/watch?v=" + id, "look https://youtu.be/" + id + "?si=abc here",
          "https://m.youtube.com/watch?list=PL1&v=" + id + "&t=3", "https://youtube.com/shorts/" + id,
          "https://music.youtube.com/watch?v=" + id })
        Equal(Mp3.VideoId(good), id, "mp3 link " + good);
      foreach (string bad in new[] {
          null, "", id, "https://evil.example/watch?v=" + id, "https://youtube.com@evil.example/watch?v=" + id,
          "https://youtube.com/playlist?list=PL1", "https://youtu.be/--exec", "https://youtu.be/" + id + "%22" })
        Equal(Mp3.VideoId(bad), null, "mp3 refuses " + bad);
      string a = new string('a', 64), b = new string('b', 64);
      Equal(Mp3.HashFor(b + "  yt-dlp\n" + a + "  yt-dlp.exe\n" + b + "  yt-dlp_x86.exe\n", "yt-dlp.exe"), a, "mp3 checksum list");
      Equal(Mp3.FirstHash("\r\nAlgorithm : SHA256\r\nHash      : " + a + "\r\n"), a, "mp3 single checksum");
      string err;
      Equal(Mp3.Start("nope", "mp3", "192", true, out err), false, "mp3 bad link starts nothing");
      Equal(Mp3.Start("https://youtu.be/" + id, "mp3", "192K --exec calc", true, out err), false, "mp3 made-up quality starts nothing");
      Equal(Mp3.Busy, false, "mp3 idle after a bad link");
      foreach (string q in new[] { "320", "192", "128" })
        Equal(Mp3.FormatArgs("mp3", q, false).Contains("--audio-quality " + q + "K"), true, "mp3 quality " + q);
      foreach (string q in new[] { "1080", "720", "480" })
        Equal(Mp3.FormatArgs("mp4", q, false).Contains("res:" + q + ","), true, "video quality " + q);
      Equal(Mp3.FormatArgs("mp3", "192", true).Contains("--embed-thumbnail"), true, "cover wanted");
      Equal(Mp3.FormatArgs("mp3", "192", false).Contains("--embed-thumbnail"), false, "cover not wanted");
      Equal(Mp3.FormatArgs("mp3", "1080", false), null, "mp3 refuses a video quality");
      Equal(Mp3.FormatArgs("exe", "192", false), null, "unknown kind refused");
      Equal(Mp3.FormatArgs(null, null, false), null, "missing options refused");

      long from, to;
      Equal(Program.MediaRange("bytes=0-", 5000000, out from, out to) && from == 0 && to == 1048575, true, "player gets a first piece");
      Equal(Program.MediaRange("bytes=4999990-", 5000000, out from, out to) && from == 4999990 && to == 4999999, true, "player gets the end");
      Equal(Program.MediaRange("bytes=-10", 5000000, out from, out to) && from == 4999990 && to == 4999999, true, "player gets the last bytes");
      Equal(Program.MediaRange("bytes=5-9", 5000000, out from, out to) && from == 5 && to == 9, true, "player gets the middle");
      Equal(Program.MediaRange("bytes=5000000-", 5000000, out from, out to), false, "past the end refused");
      Equal(Program.MediaRange("bytes=0-", 0, out from, out to), false, "empty file refused");
      Equal(Mp3.FileOf(12345), "", "unknown video has no file");

      // The list itself. Add never starts the worker, so nothing downloads.
      string link = "https://youtu.be/" + id;
      Equal(Mp3.Add(link, "mp3", "192", true, out err), true, "first video added");
      Equal(Mp3.Add(link, "mp3", "192", true, out err), false, "same video and choices only once");
      Equal(Mp3.Add(link, "mp4", "720", false, out err), true, "same video, other choices");
      Equal(Mp3.Add("https://youtu.be/aaaaaaaaaaa", "mp3", "320", false, out err), true, "third video added");
      string list = Mp3.StatusJson();
      var items = TwitchEvents.NavPublic(list) as Dictionary<string, object>;
      Equal(((System.Collections.IList)items["items"]).Count, 3, "list is readable JSON with three videos");
      Equal(list.Contains("\"kind\":\"mp4\",\"quality\":\"720\""), true, "each video keeps its own choices");
      int first = int.Parse(System.Text.RegularExpressions.Regex.Match(list, "\"n\":(\\d+)").Groups[1].Value);
      Mp3.Cancel(first + 1);
      Equal(Mp3.StatusJson().Contains("\"kind\":\"mp4\""), false, "cancel removes the one asked for");
      Equal(Mp3.StatusJson().Contains("aaaaaaaaaaa"), true, "cancel leaves the others");
      for (int i = 0; i < 60; i++) Mp3.Add("https://youtu.be/bbbbbbbbb" + i.ToString("00"), "mp3", "192", true, out err);
      Equal(err.StartsWith("The list is full"), true, "list has a limit");
      Mp3.Cancel(0);
      Equal(Mp3.StatusJson(), "{\"busy\":false,\"items\":[]}", "cancel all empties the list");
      foreach (string r in new[] { "/mp3/start", "/mp3/cancel", "/mp3/show", "/mp3/clear", "/mp3/file" })
        Equal(Call(typeof(Program), "SameOriginRequest", "GET " + r + " HTTP/1.1\r\nSec-Fetch-Site: cross-site\r\n\r\n"), false, "cross-site " + r + " blocked");
    }

    static void HeaderChecks() {
      foreach (string page in new[] { "/app", "/help/", "/control", "/layouts", "/customize/", "/alerts", "/stats", "/mp3" })
        Equal(Call(typeof(Program), "IsEmbeddedPage", page), true, "embedded page " + page);
      Equal(Call(typeof(Program), "SameOriginRequest", "GET /features/set HTTP/1.1\r\nSec-Fetch-Site: cross-site\r\n\r\n"), false, "cross-site feature toggle blocked");
      // Read the actual response writer without starting the application server.
      var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
      using (var receiver = new TcpClient()) {
        receiver.Connect((IPEndPoint)listener.LocalEndpoint);
        using (var sender = listener.AcceptTcpClient()) {
          Call(typeof(Program), "SendPrivate", sender.GetStream(), 200, "text/plain", Encoding.UTF8.GetBytes("ok"), "max-age=60");
          sender.Close();
          string response = new System.IO.StreamReader(receiver.GetStream()).ReadToEnd();
          Equal(response.Contains("Cache-Control: max-age=60\r\n"), true, "cache override preserved");
          Equal(response.Contains("X-Content-Type-Options: nosniff\r\n"), true, "nosniff preserved");
          Equal(response.Contains("Access-Control-Allow-Origin"), false, "no wildcard CORS");
        }
      }
      listener.Stop();
    }
  }
}
