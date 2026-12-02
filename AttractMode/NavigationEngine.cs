#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace RetroBatAttractMode
{
    partial class Program
    {
        private delegate bool WheelCandidateReader(out string candidate);

        private struct SelectionFileState
        {
            public string Content;
            public DateTime LastWriteTime;
            public bool Exists;
            public string InvalidationReason;

            public bool Accepted =>
                Exists &&
                string.IsNullOrEmpty(InvalidationReason) &&
                !string.IsNullOrWhiteSpace(Content);
        }

        private const int NormalSelectionAttempts = 8;
        private const int PollIntervalMs = 50;
        private const int NormalSelectionSettleMs = 350;
        private const int PrecisionEventTimeoutMs = 800;
        private const int MenuTransitionMs = 2000;
        private const int FolderTransitionMs = 500;
        private const int SystemLoadTimeoutMs = 8000;
        private const int SystemProbeAttempts = 6;
        private const int SystemEventTimeoutMs = 8000;
        private const int SystemProbeDelayMs = 700;
        private const int GameListOpenDelayMs = 400;
        private const int FolderLoadTimeoutMs = 8000;
        private const double WheelStopProgress = 0.90;
        private const int WheelFinalSettleMs = 1000;
        private const int NavigationRetryDelayMs = 2000;
        private const int ExtendedNavigationPauseMs = 60000;
        private static long LastNavigationFailureTicks;
        private static string LastWheelPhase = "";
        private static string _systemWheelPhase = "boost";

        // Fenêtre "ne faire confiance qu'aux événements postérieurs à cette date".
        // Sert après navigation utilisateur ou changement de vue côté Attract Mode.
        private static DateTime SelectionOnlyAfterUtc = DateTime.MinValue;

        private static void StopAttractMode(string reason)
        {
            LastActivityTicks = Environment.TickCount64;
            LastStopReason = reason;

            // Le contexte devient inconnu après une intervention réelle.
            WaitingForGameListLoad = false;
            PendingSystemLoad = string.Empty;
            FolderActive = false;
            ActiveFolderPath = string.Empty;
            GameListContextActive = false;
            OpenGameSystem = string.Empty;
            PendingSystemEnterLocal = DateTime.MinValue;

            // Le prochain cycle réinitialisera son contexte interne, tout en
            // conservant les fichiers de sélection produits par l'utilisateur.
            UserNavigationInvalidated = true;

            if (IsAttractModeActive)
            {
                WriteLog(reason);
            }

            IsAttractModeActive = false;
            ConsecutiveGameSelectionFailures = 0;
        }

        private static bool IsAttractModeBlocked(out string reason)
        {
            reason = string.Empty;

            if (File.Exists(RunningFile))
            {
                reason = "A game has started! Immediately disabling Attract Mode.";
                return true;
            }

            if (File.Exists(ScreensaverStartFile))
            {
                reason = "RetroBat screensaver is active. Pausing Attract Mode.";
                return true;
            }

            if (!IsEmulationStationFocused())
            {
                reason = "EmulationStation is no longer in foreground! Pausing Attract Mode.";
                return true;
            }

            return false;
        }

        private static bool ShouldStopAttractMode()
        {
            if (InputMonitor.PollActivity())
            {
                StopAttractMode("Real user input detected! Stopping Attract Mode.");
                return true;
            }

            if (IsAttractModeBlocked(out string blockedReason))
            {
                StopAttractMode(blockedReason);
                return true;
            }

            return false;
        }

        private static bool CanRetryNavigation()
        {
            long now = Environment.TickCount64;

            if (ExtendedNavigationPauseUntilTicks != 0 &&
                now < ExtendedNavigationPauseUntilTicks)
            {
                return false;
            }

            if (LastNavigationFailureTicks != 0 &&
                (now - LastNavigationFailureTicks) < NavigationRetryDelayMs)
            {
                return false;
            }

            LastNavigationFailureTicks = now;
            return true;
        }

        private static void MarkNavigationFailure()
        {
            LastNavigationFailureTicks = Environment.TickCount64;
        }

        private static void MarkGameListLoadSuccess()
        {
            ConsecutiveGameListFailures = 0;
            ExtendedNavigationPauseUntilTicks = 0;
        }

        private static void MarkGameListLoadFailure()
        {
            ConsecutiveGameListFailures++;
            MarkNavigationFailure();

            if (ConsecutiveGameListFailures >= 2)
            {
                ExtendedNavigationPauseUntilTicks = Environment.TickCount64 + ExtendedNavigationPauseMs;
                WriteLog($"[Navigation] {ConsecutiveGameListFailures} cycles failed to load a game list. Pausing Attract Mode for {ExtendedNavigationPauseMs / 1000} seconds.");
            }
        }

        private static void ResetCurrentVisitGameTracking()
        {
            DiscoveredGamesForCurrentVisit.Clear();
            DisplayedGamesForCurrentVisit.Clear();
            VisitedFoldersForCurrentVisit.Clear();
            ParentFolderPaths.Clear();
            PrecisionSelectionExhausted = false;
        }

        private static void TrackDiscoveredGame(string romPath)
        {
            string normalized = NavigationHistory.NormalizeRomPath(romPath);
            if (normalized.Length != 0)
            {
                DiscoveredGamesForCurrentVisit.Add(normalized);
            }
        }

        private static void TrackDisplayedGame(string romPath)
        {
            string normalized = NavigationHistory.NormalizeRomPath(romPath);
            if (normalized.Length != 0)
            {
                DisplayedGamesForCurrentVisit.Add(normalized);
            }
        }

        /// <summary>
        /// Après un échec de la roue rapide, le prochain essai examine chaque
        /// élément cran par cran. Un tour complet sans candidat met fin à la visite.
        /// </summary>
        private static void RegisterGameSelectionFailure(string systemName, bool insideFolder)
        {
            if (!IsAttractModeActive || ShouldStopAttractMode())
            {
                return;
            }

            ConsecutiveGameSelectionFailures++;

            if (PrecisionSelectionExhausted)
            {
                ConsecutiveGameSelectionFailures = 0;
                PrecisionSelectionExhausted = false;

                if (insideFolder)
                {
                    WriteLog($"No unshown game found in folder '{ActiveFolderPath}' of '{systemName}'. Returning to the game list.");
                    ExitFolder();
                }
                else
                {
                    WriteLog($"System '{systemName}' exhausted after a complete step-by-step pass. Returning to system list.");
                    ExitSystem();
                }

                return;
            }

            if (ConsecutiveGameSelectionFailures < 3)
            {
                WriteLog($"Game selection in '{systemName}' is not ready yet. Next attempt will use one wheel step at a time ({ConsecutiveGameSelectionFailures}/3)...");
                MarkNavigationFailure();
                return;
            }

            ConsecutiveGameSelectionFailures = 0;

            if (insideFolder)
            {
                WriteLog($"No new game found in folder '{ActiveFolderPath}' of '{systemName}'. Returning to the game list.");
                ExitFolder();
                return;
            }

            WriteLog($"No new game found in '{systemName}'. Leaving without repeating a game.");
            ExitSystem();
        }

        private static HashSet<string> ParseIgnoredSystems(string rawValue)
        {
            HashSet<string> ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(rawValue))
            {
                return ignored;
            }

            string[] entries = rawValue.Split(',', StringSplitOptions.RemoveEmptyEntries);
            foreach (string entry in entries)
            {
                string normalized = NavigationHistory.NormalizeToken(entry);
                if (normalized.Length != 0)
                {
                    ignored.Add(normalized);
                }
            }

            return ignored;
        }

        /// <summary>
        /// Valide les valeurs lues dans config.ini afin qu'une saisie incorrecte
        /// ne désactive pas accidentellement le mode attract.
        /// </summary>
        public static void NormalizeConfiguration()
        {
            // La roue native est désormais toujours active.
            WheelSelection = true;

            if (GameDisplayDelay < 1)
            {
                GameDisplayDelay = 1;
            }

            if (InactivityTimeout < 1)
            {
                InactivityTimeout = 1;
            }

            if (MaxGamesPerSystem < 1)
            {
                MaxGamesPerSystem = 1;
            }

            if (MinSystemsBeforeRepeat < 0)
            {
                MinSystemsBeforeRepeat = 0;
            }

            if (MinScrollTicks < 1)
            {
                MinScrollTicks = 1;
            }

            if (MaxScrollTicks < MinScrollTicks)
            {
                MaxScrollTicks = MinScrollTicks;
            }

            if (MinScrollDelayMs < 0)
            {
                MinScrollDelayMs = 0;
            }

            if (MaxScrollDelayMs < MinScrollDelayMs)
            {
                MaxScrollDelayMs = MinScrollDelayMs;
            }

            if (WheelMinTicks < 1)
            {
                WheelMinTicks = 1;
            }

            // Les scripts system-selected/game-selected sont exécutés à chaque
            // changement de sélection. Une roue trop rapide fait donc spawner
            // beaucoup trop de processus script.exe/cmd.exe et bloque ES.
            // On borne le débit : pas plus de 8 ticks par batch, 180 ms max
            // entre deux ticks et 3 secondes max par roue.
            if (WheelMinTicks > 8)
            {
                WheelMinTicks = 8;
            }

            if (WheelMaxTicks > 8)
            {
                WheelMaxTicks = 8;
            }

            if (WheelMaxTicks < WheelMinTicks)
            {
                WheelMaxTicks = WheelMinTicks;
            }

            if (WheelStartDelayMs < 20)
            {
                WheelStartDelayMs = 20;
            }

            if (WheelStartDelayMs > 120)
            {
                WheelStartDelayMs = 120;
            }

            if (WheelEndDelayMs < WheelStartDelayMs)
            {
                WheelEndDelayMs = WheelStartDelayMs;
            }

            if (WheelEndDelayMs > 240)
            {
                WheelEndDelayMs = 240;
            }

            if (WheelDurationMs < 1000)
            {
                WheelDurationMs = 1000;
            }

            if (WheelDurationMs > 3000)
            {
                WheelDurationMs = 3000;
            }

            if (WheelIgnoredExtensionMs < 0)
            {
                WheelIgnoredExtensionMs = 0;
            }

            if (WheelBoostMinMs < 0)
            {
                WheelBoostMinMs = 0;
            }

            if (WheelBoostMaxMs < WheelBoostMinMs)
            {
                WheelBoostMaxMs = WheelBoostMinMs;
            }

            if (WheelBoostMaxMs > WheelDurationMs)
            {
                WheelBoostMaxMs = WheelDurationMs;
            }

            if (WheelBoostMinMs > WheelBoostMaxMs)
            {
                WheelBoostMinMs = WheelBoostMaxMs;
            }

            if (WheelFastIntervalMs < 0)
            {
                WheelFastIntervalMs = 0;
            }

            if (WheelSlowIntervalMs < WheelFastIntervalMs)
            {
                WheelSlowIntervalMs = WheelFastIntervalMs;
            }

            if (WheelFinalIntervalMs < WheelSlowIntervalMs)
            {
                WheelFinalIntervalMs = WheelSlowIntervalMs;
            }

            if (WheelFinalIntervalMs > 2000)
            {
                WheelFinalIntervalMs = 2000;
            }

            if (WheelFastPulseMs < 50)
            {
                WheelFastPulseMs = 1;
            }

            if (WheelFastPulseMs > 200)
            {
                WheelFastPulseMs = 200;
            }

            if (WheelSlowPulseMs < 100)
            {
                WheelSlowPulseMs = WheelFastPulseMs;
            }

            if (WheelSlowPulseMs > 400)
            {
                WheelSlowPulseMs = 400;
            }

            Navigation.MinSystemsBeforeRepeat = MinSystemsBeforeRepeat;
            IgnoredSystems = ParseIgnoredSystems(IgnoredSystemsText);

            // La phase de roue système est réinitialisée à chaque rechargement de config.
            _systemWheelPhase = "boost";
        }

        private static bool InterruptibleDelay(int totalMilliseconds, Func<int, bool> progressReporter = null)
        {
            if (totalMilliseconds <= 0)
            {
                return true;
            }

            long startedTicks = Environment.TickCount64;
            long nextReportTicks = startedTicks + 1000;

            while (true)
            {
                if (ShouldStopAttractMode())
                {
                    return false;
                }

                long now = Environment.TickCount64;
                int elapsed = (int)(now - startedTicks);
                if (elapsed >= totalMilliseconds)
                {
                    return true;
                }

                if (progressReporter != null && now >= nextReportTicks)
                {
                    if (!progressReporter(elapsed))
                    {
                        return false;
                    }

                    nextReportTicks += 1000;
                }

                int remaining = totalMilliseconds - elapsed;
                int wait = remaining < PollIntervalMs ? remaining : PollIntervalMs;
                Thread.Sleep(wait);
            }
        }

        // ====================================================================
        // LECTURE DU CONTEXTE FOURNI PAR LES SCRIPTS RETROBAT
        // ====================================================================
        static string CleanSystemToken(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            return value.Trim().Trim('"').Trim();
        }

        private static bool IsExpectedGameContext(string selectedSystem, string gameSystem, string expectedSystem)
        {
            string expected = CleanSystemToken(expectedSystem);
            if (expected.Length == 0)
            {
                return false;
            }

            // Une collection peut contenir des jeux dont le système réel diffère
            // du nom affiché dans system-selected.txt (ex. 2players/megadrive).
            return string.Equals(CleanSystemToken(selectedSystem), expected, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(CleanSystemToken(gameSystem), expected, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPathInsideFolder(string candidatePath, string folderPath)
        {
            string candidate = NavigationHistory.NormalizeRomPath(candidatePath);
            string folder = NavigationHistory.NormalizeRomPath(folderPath);
            return candidate.Length > 0 &&
                   folder.Length > 0 &&
                   candidate.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static bool CheckIfInsideGameList(out string currentSystem)
        {
            currentSystem = string.Empty;

            if (!File.Exists(SystemFile))
            {
                return false;
            }

            try
            {
                // Certains événements RetroBat fournissent des noms de collection
                // entre guillemets. On compare toujours sans guillemets.
                currentSystem = ReadSelectedSystem();

                if (GameListContextActive && !string.IsNullOrWhiteSpace(OpenGameSystem))
                {
                    // Une fois un système ouvert, le fichier system-selected peut
                    // continuer à afficher le nom d'une collection parente.
                    ReadSelectedGame(out string contextGameSystem, out string contextRomPath, out string contextGameName);
                    if (!string.IsNullOrWhiteSpace(contextRomPath))
                    {
                        currentSystem = OpenGameSystem;
                        return true;
                    }

                    GameListContextActive = false;
                    OpenGameSystem = string.Empty;
                    return false;
                }

                if (string.IsNullOrWhiteSpace(currentSystem) || !File.Exists(GameFile))
                {
                    return false;
                }

                DateTime systemTime = File.GetLastWriteTime(SystemFile);
                DateTime gameTime = File.GetLastWriteTime(GameFile);

                // Règle principale : on ne peut pas être dans la liste des jeux si
                // system-selected.txt a été écrit après game-selected.txt.
                if (gameTime < systemTime)
                {
                    return false;
                }

                ReadSelectedGame(out string gameSystem, out string romPath, out string gameName);
                if (string.IsNullOrWhiteSpace(romPath))
                {
                    return false;
                }

                // Le contenu reste une sécurité si les deux horodaturs sont égaux.
                // On autorise le système réel du jeu quand il diffère du système
                // affiché, car les collections peuvent conserver l'ancien nom.
                string expectedSystem = CleanSystemToken(gameSystem);
                if (!string.IsNullOrWhiteSpace(expectedSystem))
                {
                    currentSystem = expectedSystem;
                }

                return true;
            }
            catch (Exception ex)
            {
                WriteConsole($"[File locked]: {ex.Message}");
            }

            return false;
        }

        static string ReadSelectedSystem()
        {
            return CleanSystemToken(ReadSelectionFileWithRetry(SystemFile));
        }

        private static DateTime GetSelectionWriteTime(string path)
        {
            try
            {
                return File.Exists(path) ? File.GetLastWriteTime(path) : DateTime.MinValue;
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        private static bool WaitForFreshSelectionWrite(string path, DateTime previousWriteTime, int timeoutMilliseconds)
        {
            long deadlineTicks = Environment.TickCount64 + timeoutMilliseconds;
            while (Environment.TickCount64 < deadlineTicks)
            {
                if (GetSelectionWriteTime(path) > previousWriteTime)
                {
                    return true;
                }

                if (!InterruptibleDelay(PollIntervalMs))
                {
                    return false;
                }
            }

            return GetSelectionWriteTime(path) > previousWriteTime;
        }

        private static string GetSelectionInvalidationReason(string path, DateTime writeTime)
        {
            DateTime invalidatedAt = string.Equals(path, GameFile, StringComparison.OrdinalIgnoreCase)
                ? GameSelectionInvalidatedAt
                : string.Equals(path, SystemFile, StringComparison.OrdinalIgnoreCase)
                    ? SystemSelectionInvalidatedAt
                    : DateTime.MinValue;

            if (invalidatedAt != DateTime.MinValue && writeTime <= invalidatedAt)
            {
                return $"invalidated at {invalidatedAt:HH:mm:ss.fff}";
            }

            if (SelectionOnlyAfterUtc != DateTime.MinValue && writeTime < SelectionOnlyAfterUtc)
            {
                return $"before selection epoch {SelectionOnlyAfterUtc:HH:mm:ss.fff}";
            }

            return string.Empty;
        }

        static string DescribeSelectionFile(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return $"absent path='{path}'";
                }

                var info = new FileInfo(path);
                string content = info.Length > 0 ? File.ReadAllText(path).Trim() : string.Empty;
                string compact = content.Replace("\r", " ").Replace("\n", " ");
                string invalidationReason = GetSelectionInvalidationReason(path, info.LastWriteTime);
                bool accepted = invalidationReason.Length == 0;
                string state = accepted
                    ? "accepted=true stale=false"
                    : $"accepted=false stale=true reason='{invalidationReason}'";

                // Le contenu est toujours journalisé en entier. Les points de
                // suspension ne doivent jamais masquer la fin du chemin du jeu.
                return $"timestamp={info.LastWriteTime:HH:mm:ss.fff} bytes={info.Length} {state} content='{compact}'";
            }
            catch (Exception ex)
            {
                return $"locked path='{path}' error='{ex.Message}'";
            }
        }

        static bool WaitFreshSystemSelectionEvent(int timeoutMilliseconds)
        {
            long deadlineTicks = Environment.TickCount64 + timeoutMilliseconds;
            long nextLogTicks = 0;
            int impulseCount = 0;

            while (Environment.TickCount64 < deadlineTicks)
            {
                if (ShouldStopAttractMode())
                {
                    return false;
                }

                string candidate = ReadSelectedSystem();
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    return true;
                }

                if (nextLogTicks == 0 || Environment.TickCount64 >= nextLogTicks)
                {
                    nextLogTicks = Environment.TickCount64 + 1000;
                    WriteLog($"[Navigation] Waiting for system-selected event... ({impulseCount} impulses) | file={DescribeSelectionFile(SystemFile)}");
                }

                if (!SendSystemWheelPulse(250, false))
                {
                    return false;
                }

                impulseCount++;
            }

            WriteLog($"[Navigation] Timeout waiting for system-selected event. | file={DescribeSelectionFile(SystemFile)}");
            return false;
        }

        static string GetSystemCandidateRejectReason(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return "no fresh system-selected event";
            }

            if (IsIgnoredSystem(candidate))
            {
                return $"system '{candidate}' is in IgnoredSystems";
            }

            if (!Navigation.IsSystemEligible(candidate))
            {
                return $"system '{candidate}' was opened recently";
            }

            SelectionSnapshot snapshot = GetSelectionSnapshot();
            if (snapshot.View != SelectionView.SystemPicker)
            {
                return $"stable view is {snapshot.View}/{snapshot.SystemName}/{snapshot.GameSystem}";
            }

            return "candidate was not stable during wheel stop";
        }

        private static SelectionFileState ReadSelectionFileState(string path)
        {
            SelectionFileState state = new SelectionFileState
            {
                Content = string.Empty,
                LastWriteTime = DateTime.MinValue,
                Exists = false,
                InvalidationReason = "absent"
            };

            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (!File.Exists(path))
                    {
                        return state;
                    }

                    DateTime beforeRead = File.GetLastWriteTime(path);
                    state.Exists = true;
                    state.LastWriteTime = beforeRead;
                    state.InvalidationReason = GetSelectionInvalidationReason(path, beforeRead);
                    if (state.InvalidationReason.Length != 0)
                    {
                        Thread.Sleep(35);
                        continue;
                    }

                    string content = File.ReadAllText(path);
                    DateTime afterRead = File.GetLastWriteTime(path);
                    if (afterRead != beforeRead)
                    {
                        // Le script a remplacé le fichier pendant la lecture : le
                        // contenu et l'horodatage ne doivent jamais être mélangés.
                        state.InvalidationReason = "file changed during read";
                        Thread.Sleep(35);
                        continue;
                    }

                    state.Content = content;
                    state.LastWriteTime = afterRead;
                    state.InvalidationReason = GetSelectionInvalidationReason(path, afterRead);
                    return state;
                }
                catch
                {
                    state.InvalidationReason = "locked or unreadable";
                }

                Thread.Sleep(35);
            }

            return state;
        }

        static string ReadSelectionFileWithRetry(string path)
        {
            SelectionFileState state = ReadSelectionFileState(path);
            return state.Accepted ? state.Content : string.Empty;
        }

        static void ReadSelectedGame(out string systemName, out string romPath, out string gameName)
        {
            ParseSelectedGame(ReadSelectionFileWithRetry(GameFile), out systemName, out romPath, out gameName);
        }

        private static void ParseSelectedGame(string content, out string systemName, out string romPath, out string gameName)
        {
            systemName = string.Empty;
            romPath = string.Empty;
            gameName = string.Empty;

            try
            {
                content = (content ?? string.Empty).Trim();
                int firstSpace = content.IndexOf(' ');
                if (firstSpace <= 0)
                {
                    return;
                }

                systemName = CleanSystemToken(content.Substring(0, firstSpace).Trim());
                string remaining = content.Substring(firstSpace + 1).Trim();
                if (remaining.Length == 0)
                {
                    return;
                }

                // Cas 1 : le chemin est déjà quoté par le script RetroBat, car il
                // contient des espaces. Exemple :
                // systeme "R:/chemin/avec espaces.rom" "Titre du jeu"
                if (remaining.StartsWith("\""))
                {
                    int closingQuote = remaining.IndexOf('"', 1);
                    if (closingQuote > 0)
                    {
                        romPath = remaining.Substring(1, closingQuote - 1).Trim();
                        string afterRom = remaining.Substring(closingQuote + 1).Trim();

                        if (afterRom.StartsWith("\""))
                        {
                            int closingTitle = afterRom.LastIndexOf('"');
                            if (closingTitle > 0)
                            {
                                gameName = afterRom.Substring(1, closingTitle - 1).Trim();
                            }
                            else
                            {
                                gameName = afterRom.Trim('"').Trim();
                            }
                        }
                        else
                        {
                            gameName = afterRom;
                        }

                        if (gameName.Length == 0)
                        {
                            gameName = GetDisplayNameFromRom(romPath);
                        }

                        return;
                    }
                }

                // Cas 2 : chemin non quoté puis titre quoté.
                int firstQuote = remaining.IndexOf('"');
                if (firstQuote > 0)
                {
                    romPath = remaining.Substring(0, firstQuote).Trim();
                    int lastQuote = remaining.LastIndexOf('"');
                    if (lastQuote > firstQuote)
                    {
                        gameName = remaining.Substring(firstQuote + 1, lastQuote - firstQuote - 1).Trim();
                    }
                    else
                    {
                        gameName = remaining.Substring(firstQuote).Trim('"').Trim();
                    }
                }
                else
                {
                    romPath = remaining;
                    gameName = GetDisplayNameFromRom(remaining);
                }

                if (gameName.Length == 0)
                {
                    gameName = GetDisplayNameFromRom(romPath);
                }
            }
            catch
            {
                systemName = string.Empty;
                romPath = string.Empty;
                gameName = string.Empty;
            }
        }

        static string GetDisplayNameFromRom(string romPath)
        {
            if (string.IsNullOrWhiteSpace(romPath))
            {
                return string.Empty;
            }

            try
            {
                return Path.GetFileName(romPath.Trim('"'));
            }
            catch
            {
                return romPath.Trim('"');
            }
        }

        private static bool IsParentFolderSelection(string romPath)
        {
            string normalized = NavigationHistory.NormalizeRomPath(romPath);
            return normalized == ".." ||
                   normalized == "." ||
                   normalized.EndsWith("\\..", StringComparison.Ordinal) ||
                   normalized.EndsWith("\\.", StringComparison.Ordinal);
        }

        internal static bool IsFolderSelection(string romPath)
        {
            if (string.IsNullOrWhiteSpace(romPath) || IsParentFolderSelection(romPath))
            {
                return false;
            }

            string candidatePath = romPath.Trim().Trim('"').Trim().TrimEnd('\\', '/');
            if (candidatePath.Length == 0)
            {
                return false;
            }

            // Sécurité anti-lancement : un chemin portant une extension est un jeu
            // pour EmulationStation, même si Windows le présente comme répertoire.
            // Enter ne doit jamais être envoyé pour l'ouvrir comme un dossier.
            if (Path.HasExtension(candidatePath))
            {
                return false;
            }

            try
            {
                if (Directory.Exists(candidatePath))
                {
                    return true;
                }

                // Un fichier réel reste un jeu, même si son nom n'a pas d'extension.
                if (File.Exists(candidatePath))
                {
                    return false;
                }
            }
            catch
            {
                // Les chemins virtuels sans extension restent des dossiers.
            }

            return true;
        }

        private static bool IsSystemRomRoot(string romPath)
        {
            try
            {
                string normalized = NavigationHistory.NormalizeRomPath(romPath);
                if (normalized.Length == 0)
                {
                    return false;
                }

                // Un élément directement sous /roms/ est la racine d'un système,
                // pas un dossier à rouvrir (ex. /roms/windows).
                string parent = Path.GetDirectoryName(normalized);
                return string.Equals(Path.GetFileName(parent), "roms", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        static bool IsSameRomPath(string left, string right)
        {
            return string.Equals(
                NavigationHistory.NormalizeRomPath(left),
                NavigationHistory.NormalizeRomPath(right),
                StringComparison.OrdinalIgnoreCase);
        }

        static void InvalidateGameSelection(string reason)
        {
            // Ne plus supprimer le fichier pendant une sélection : on le marque
            // comme périmé et on attend le prochain événement EmulationStation.
            GameSelectionInvalidatedAt = DateTime.Now;
            WriteLog($"Marked stale game-selected.txt: {reason}");
        }

        static void InvalidateSystemSelection(string reason)
        {
            // Même stratégie pour system-selected.txt : marqueur temporel plutôt
            // que suppression, afin de ne pas perdre le contexte utile.
            SystemSelectionInvalidatedAt = DateTime.Now;
            WriteLog($"Marked stale system-selected.txt: {reason}");
        }

        static void StartSelectionEpoch(string reason)
        {
            // Aucun fichier antérieur à cette action n'est utilisable comme
            // contexte. Les événements générés ensuite deviennent la référence.
            SelectionOnlyAfterUtc = DateTime.Now;
            SystemSelectionInvalidatedAt = SelectionOnlyAfterUtc;
            GameSelectionInvalidatedAt = SelectionOnlyAfterUtc;
            WriteLog($"Selection epoch started: {reason}");
        }

        static SelectionSnapshot GetSelectionSnapshot()
        {
            SelectionFileState systemState = ReadSelectionFileState(SystemFile);
            SelectionFileState gameState = ReadSelectionFileState(GameFile);

            string rawSystem = systemState.Accepted ? systemState.Content : string.Empty;
            string rawGame = gameState.Accepted ? gameState.Content : string.Empty;
            DateTime systemStampUtc = systemState.LastWriteTime;
            DateTime gameStampUtc = gameState.LastWriteTime;

            // Le jeu est parsé depuis la même capture que son horodatage, sans
            // seconde lecture susceptible de mélanger deux événements successifs.
            ParseSelectedGame(rawGame, out string gameSystem, out string romPath, out string gameName);

            bool hasSystemEvent = !string.IsNullOrWhiteSpace(rawSystem);
            bool hasGameEvent = !string.IsNullOrWhiteSpace(rawGame) &&
                                !string.IsNullOrWhiteSpace(romPath);

            SelectionView view = SelectionView.Unknown;
            if (hasGameEvent)
            {
                // Si system-selected.txt est postérieur à game-selected.txt,
                // la vue la plusprobable est la liste système.
                view = hasSystemEvent && systemStampUtc > gameStampUtc
                    ? SelectionView.SystemPicker
                    : SelectionView.GameList;
            }
            else if (hasSystemEvent)
            {
                view = SelectionView.SystemPicker;
            }

            return SelectionSnapshot.Create(
                view,
                CleanSystemToken(rawSystem),
                CleanSystemToken(gameSystem),
                romPath,
                gameName,
                rawSystem,
                rawGame,
                hasSystemEvent,
                hasGameEvent,
                systemStampUtc,
                gameStampUtc);
        }

        static SelectionSnapshot GetStableSelectionSnapshot(int settleMilliseconds, int timeoutMilliseconds)
        {
            SelectionSnapshot previous = GetSelectionSnapshot();
            long deadlineTicks = Environment.TickCount64 + Math.Max(100, timeoutMilliseconds);
            int settleDelay = Math.Max(20, settleMilliseconds);

            while (Environment.TickCount64 < deadlineTicks)
            {
                Thread.Sleep(settleDelay);

                SelectionSnapshot current = GetSelectionSnapshot();
                if (current.View != SelectionView.Unknown &&
                    string.Equals(previous.Signature(), current.Signature(), StringComparison.Ordinal))
                {
                    return current;
                }

                previous = current;
            }

            return previous;
        }

        // ====================================================================
        // ATTENTE DU CONTEXTE RÉELLEMENT ÉCRIT PAR EMULATIONSTATION
        // ====================================================================
        static bool WaitForGameSystemLoad(string expectedSystem)
        {
            const int maximumEnterAttempts = 2;
            string lastMessage = string.Empty;
            SelectionSnapshot lastSnapshot = SelectionSnapshot.Unknown();
            int completedAttempt = 0;

            for (int enterAttempt = 1; enterAttempt <= maximumEnterAttempts; enterAttempt++)
            {
                completedAttempt = enterAttempt;
                long deadlineTicks = Environment.TickCount64 + SystemLoadTimeoutMs;

                while (Environment.TickCount64 < deadlineTicks)
                {
                    if (ShouldStopAttractMode())
                    {
                        return false;
                    }

                    SelectionSnapshot snapshot = GetStableSelectionSnapshot(400, 1200);
                    lastSnapshot = snapshot;

                    if (snapshot.View == SelectionView.GameList &&
                        snapshot.HasGameEvent &&
                        !string.IsNullOrWhiteSpace(snapshot.RomPath) &&
                        IsExpectedGameContext(snapshot.SystemName, snapshot.GameSystem, expectedSystem))
                    {
                        OpenGameSystem = expectedSystem;
                        GameListContextActive = true;
                        MarkGameListLoadSuccess();
                        WriteLog($"[Navigation] Game list loaded for '{expectedSystem}' | game-system='{snapshot.GameSystem}' | selection='{snapshot.RomPath}'.");
                        return true;
                    }

                    string message = snapshot.View == SelectionView.SystemPicker && string.Equals(snapshot.SystemName, expectedSystem, StringComparison.OrdinalIgnoreCase)
                        ? $"Loading '{expectedSystem}': waiting passively for a game selection event..."
                        : $"Loading '{expectedSystem}': current view is '{snapshot.View}/{snapshot.SystemName}/{snapshot.GameSystem}'...";

                    if (!string.Equals(message, lastMessage, StringComparison.Ordinal))
                    {
                        WriteConsole(message);
                        lastMessage = message;
                    }

                    // Aucune molette n'est envoyée tant que la liste du système
                    // n'est pas confirmée. On évite ainsi de naviguer ailleurs.
                    if (!InterruptibleDelay(200))
                    {
                        return false;
                    }
                }

                if (enterAttempt < maximumEnterAttempts)
                {
                    SelectionSnapshot retrySnapshot = GetStableSelectionSnapshot(400, 1200);
                    lastSnapshot = retrySnapshot;

                    if (retrySnapshot.View != SelectionView.SystemPicker ||
                        !string.Equals(retrySnapshot.SystemName, expectedSystem, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }

                    WriteLog($"[Navigation] System '{expectedSystem}' is still visibly selected. Retrying Enter once without wheel probes.");
                    PendingSystemEnterLocal = DateTime.Now;
                    InvalidateGameSelection($"before retrying system '{expectedSystem}'");
                    ushort enterVirtualKey = GetVirtualKey(EnterKey, 0x58);
                    InputSimulator.SendKey(enterVirtualKey);
                }
            }

            WriteLog($"System '{expectedSystem}' did not produce a matching game event after {completedAttempt} passive attempt(s). Last view={lastSnapshot.View}/{lastSnapshot.SystemName}/{lastSnapshot.GameSystem}/{lastSnapshot.RomPath}.");
            return false;
        }

        // ====================================================================
        // SCROLLING / ROUE
        // ====================================================================
        private static int NextScrollDelay()
        {
            int minimum = Math.Max(0, MinScrollDelayMs);
            int maximum = Math.Max(minimum, MaxScrollDelayMs);

            return Rand.Next(minimum, maximum + 1);
        }

        private static bool ScrollNormalWheel()
        {
            int direction = Rand.Next(0, 2) == 0 ? 1 : -1;
            int minimum = Math.Max(1, MinScrollTicks);
            int maximum = Math.Max(minimum, MaxScrollTicks);

            int ticks = Rand.Next(minimum, maximum + 1);

            if (AvoidImmediateScrollRepeat && maximum > minimum && LastScrollTickCount >= minimum && LastScrollTickCount <= maximum)
            {
                int attempts = 0;
                while (ticks == LastScrollTickCount && attempts < 8)
                {
                    ticks = Rand.Next(minimum, maximum + 1);
                    attempts++;
                }
            }

            LastScrollTickCount = ticks;
            WriteLog($"Scrolling simulation: {(direction == 1 ? "UP" : "DOWN")} {ticks} steps...");

            for (int i = 0; i < ticks; i++)
            {
                if (!SendWheelPulse(WheelFastIntervalMs))
                {
                    return false;
                }
            }

            return true;
        }

        private static int PickWheelBatchTicks(double progress)
        {
            int low = Math.Max(1, WheelMinTicks);
            int high = Math.Max(low, WheelMaxTicks);
            int baseTicks = Rand.Next(low, high + 1);

            double slowdown = 1.0 - (Math.Abs(progress) * 0.85);
            int scaled = (int)Math.Round(baseTicks * slowdown);

            return scaled < 1 ? 1 : scaled;
        }

        private static int WheelTickDelay(double progress)
        {
            int fastDelay = Math.Max(20, WheelStartDelayMs);
            int slowDelay = Math.Max(fastDelay, WheelEndDelayMs);

            double t = Math.Min(1.0, Math.Max(0.0, Math.Abs(progress)));
            const double accelEnd = 0.20;
            const double decelStart = 0.60;

            int gap;
            string phase;

            if (t < accelEnd)
            {
                double pace = t / accelEnd;
                gap = (int)Math.Round(slowDelay + ((fastDelay - slowDelay) * pace));
                phase = "accel";
            }
            else if (t > decelStart)
            {
                double pace = (t - decelStart) / (1.0 - decelStart);
                gap = (int)Math.Round(fastDelay + ((slowDelay - fastDelay) * pace));
                phase = "freinage";
            }
            else
            {
                gap = fastDelay;
                phase = "vitesse";
            }

            if (!string.Equals(phase, LastWheelPhase, StringComparison.Ordinal))
            {
                LastWheelPhase = phase;
                WriteLog($"[Wheel] phase={phase} espacement={gap} ms");
            }

            return gap;
        }

        /// <summary>
        /// Roue rapide au début, puis ralentissement progressif. La sélection
        /// n'est acceptée qu'à la fin du ralentissement.
        /// </summary>
        private static bool SendWheelPulse(int restMilliseconds)
        {
            if (ShouldStopAttractMode())
            {
                return false;
            }

            // Un delta négatif correspond à un cran de molette vers le bas.
            if (!InputSimulator.SendWheelStep(-1))
            {
                return false;
            }

            if (restMilliseconds <= 0)
            {
                return true;
            }

            return InterruptibleDelay(restMilliseconds);
        }

        private static ushort ArrowKeyVirtualKey(string keyName)
        {
            switch (CleanSystemToken(keyName))
            {
                case "LEFT": return 0x25;
                case "UP": return 0x26;
                case "DOWN": return 0x28;
                default: return 0x27;
            }
        }

        private static string CurrentSystemWheelKey()
        {
            return string.Equals(_systemWheelPhase, "brake", StringComparison.OrdinalIgnoreCase)
                ? SystemBrakeKey
                : SystemBoostKey;
        }

        private static void SetSystemWheelPhase(bool isBrakePhase)
        {
            _systemWheelPhase = isBrakePhase ? "brake" : "boost";
        }

        private static bool SendSystemWheelPulse(int restMilliseconds, bool isBrakePhase)
        {
            SetSystemWheelPhase(isBrakePhase);
            string key = CurrentSystemWheelKey();
            return SendArrowImpulse(key, ArrowKeyVirtualKey(key), WheelFastPulseMs, restMilliseconds);
        }

        private static bool SendWheelOrArrowPulse(
            bool useMouseWheel,
            string keyName,
            ushort defaultVirtualKey,
            int pulseMs,
            int restMs)
        {
            return useMouseWheel
                ? SendWheelPulse(restMs)
                : SendArrowImpulse(keyName, defaultVirtualKey, pulseMs, restMs);
        }

        private static bool SendArrowImpulse(string keyName, ushort defaultVirtualKey, int pulseMs, int restMs)
        {
            if (string.IsNullOrWhiteSpace(keyName))
            {
                return false;
            }

            int pulse = Math.Max(1, pulseMs);
            int rest = Math.Max(0, restMs);
            ushort virtualKey = GetVirtualKey(keyName, defaultVirtualKey);

            // Un seul keydown puis keyup par impulsion. Windows ne conserve donc
            // pas une auto-répétition incontrôlable derrière la touche.
            if (!InputSimulator.SendKeyDown(virtualKey))
            {
                return false;
            }

            if (!InterruptibleDelay(pulse))
            {
                // Sécurité : la touche est toujours relâchée si l'utilisateur
                // intervient pendant l'impulsion.
                InputSimulator.SendKeyUp(virtualKey);
                return false;
            }

            if (!InputSimulator.SendKeyUp(virtualKey))
            {
                return false;
            }

            if (rest == 0)
            {
                return true;
            }

            return InterruptibleDelay(rest);
        }

        private static bool TryWheelSelect(
            WheelCandidateReader readCandidate,
            Func<string, bool> isCandidateAcceptable,
            Func<string, bool> isCandidateIgnored,
            string context,
            bool useMouseWheel,
            out string selectedCandidate)
        {
            selectedCandidate = string.Empty;

            long startedTicks = Environment.TickCount64;
            int baseDuration = Math.Max(1000, WheelDurationMs);
            int ignoredExtension = Math.Max(0, WheelIgnoredExtensionMs);
            int extraDurationMs = 0;
            int maximumTotalDuration = baseDuration + (baseDuration / 2) + (ignoredExtension * 4) + 5000;
            long nextIgnoredLogTicks = startedTicks;
            int boostDurationMs = Rand.Next(WheelBoostMinMs, WheelBoostMaxMs + 1);

            LastWheelPhase = string.Empty;

            // Phase de préparation : après un changement de vue, EmulationStation
            // n'écrit pas toujours immédiatement system-selected/game-selected.
            // On envoie quelques impulsions espacées pour forcer un premier
            // événement, sans empiler plusieurs scripts.
            if (!readCandidate(out string initialCandidate))
            {
                for (int probe = 0; probe < 3; probe++)
                {
                    if (ShouldStopAttractMode())
                    {
                        return false;
                    }

                    if (useMouseWheel)
                    {
                        if (!SendWheelPulse(WheelFastIntervalMs))
                        {
                            return false;
                        }
                    }
                    else if (!SendSystemWheelPulse(WheelFastIntervalMs, false))
                    {
                        return false;
                    }

                    if (readCandidate(out initialCandidate))
                    {
                        break;
                    }
                }
            }

            while (true)
            {
                long now = Environment.TickCount64;
                int elapsed = (int)(now - startedTicks);

                if (elapsed >= baseDuration + extraDurationMs)
                {
                    bool extendedForIgnored = false;

                    // Dernière fenêtre de stabilisation : la dernière écriture du
                    // script peut arriver juste après la dernière impulsion.
                    for (int settleStep = 0; settleStep * PollIntervalMs < WheelFinalSettleMs; settleStep++)
                    {
                        if (ShouldStopAttractMode())
                        {
                            return false;
                        }

                        if (readCandidate(out string finalCandidate))
                        {
                            if (isCandidateIgnored != null && isCandidateIgnored(finalCandidate))
                            {
                                if (elapsed >= maximumTotalDuration)
                                {
                                    return false;
                                }

                                extraDurationMs += ignoredExtension;
                                WriteLog($"[Wheel] {context} landed on ignored item. Extending the spin...");
                                extendedForIgnored = true;
                                break;
                            }

                            if (isCandidateAcceptable(finalCandidate))
                            {
                                selectedCandidate = finalCandidate;
                                WriteLog($"[Wheel] {context} stopped on '{selectedCandidate}' after {elapsed} ms.");
                                return true;
                            }
                        }

                        if (!InterruptibleDelay(PollIntervalMs))
                        {
                            return false;
                        }
                    }

                    if (extendedForIgnored)
                    {
                        continue;
                    }

                    return false;
                }

                double progress = Math.Min(1.0, (double)elapsed / baseDuration);
                bool useBoost = elapsed < boostDurationMs;

                int interval;

                // Effet "roue" : vitesse rapide au début, puis impulsions de plus
                // en plus espacées jusqu'à l'arrêt.
                if (useBoost)
                {
                    interval = WheelFastIntervalMs;
                }
                else
                {
                    double brakeProgress = Math.Min(1.0, Math.Max(0.0,
                        (double)(elapsed - boostDurationMs) / Math.Max(1, baseDuration - boostDurationMs)));

                    interval = (int)Math.Round(
                        WheelFastIntervalMs +
                        ((WheelFinalIntervalMs - WheelFastIntervalMs) * Math.Pow(brakeProgress, 1.5)));
                }

                int pulseMs = progress < 0.65
                    ? WheelFastPulseMs
                    : WheelSlowPulseMs;

                if (useMouseWheel)
                {
                    if (!SendWheelPulse(interval))
                    {
                        return false;
                    }
                }
                else if (!SendSystemWheelPulse(interval, !useBoost))
                {
                    return false;
                }

                if (!readCandidate(out string candidate))
                {
                    continue;
                }

                if (isCandidateIgnored != null && isCandidateIgnored(candidate))
                {
                    if (elapsed >= maximumTotalDuration)
                    {
                        return false;
                    }

                    extraDurationMs += ignoredExtension;

                    if (now >= nextIgnoredLogTicks)
                    {
                        WriteLog($"[Wheel] {context} landed on ignored item '{candidate}'. Extending the spin...");
                        nextIgnoredLogTicks = now + 1500;
                    }

                    continue;
                }

                // Ne pas s'arrêter sur le premier candidat valide : la roue native
                // doit terminer sa décélération avant l'arrêt final.
            }
        }

        private static bool TryPrecisionGameSelect(
            WheelCandidateReader readCandidate,
            Func<string, bool> isCandidateAcceptable,
            string context,
            out string selectedCandidate)
        {
            selectedCandidate = string.Empty;
            HashSet<string> examined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int consecutiveReadFailures = 0;

            WriteLog($"[Wheel] {context}: switching to step-by-step selection to avoid skipping games or folders.");

            for (int step = 0; step < 256; step++)
            {
                DateTime previousWriteTime = GetSelectionWriteTime(GameFile);
                if (!SendWheelPulse(NormalSelectionSettleMs))
                {
                    return false;
                }

                bool hasFreshEvent = WaitForFreshSelectionWrite(GameFile, previousWriteTime, PrecisionEventTimeoutMs);
                string candidate = string.Empty;

                // Un ancien contenu relu après un cran n'est pas un nouvel élément.
                // Il ne doit jamais provoquer une fausse sortie "un seul item".
                if (!hasFreshEvent || !readCandidate(out candidate) || string.IsNullOrWhiteSpace(candidate))
                {
                    consecutiveReadFailures++;
                    if (consecutiveReadFailures >= 3)
                    {
                        WriteLog($"[Wheel] {context}: step-by-step selection stopped after three attempts without a fresh game-selected event.");
                        return false;
                    }

                    continue;
                }

                consecutiveReadFailures = 0;
                string normalized = NavigationHistory.NormalizeRomPath(candidate);
                if (normalized.Length == 0)
                {
                    continue;
                }

                if (!examined.Add(normalized))
                {
                    PrecisionSelectionExhausted = true;
                    WriteLog($"[Wheel] {context}: complete step-by-step pass finished after {examined.Count} unique items; no unshown game or unvisited folder remains.");
                    return false;
                }

                bool acceptable = isCandidateAcceptable(candidate);
                string candidateType = IsParentFolderSelection(candidate)
                    ? "parent"
                    : IsFolderSelection(candidate) ? "folder" : "game";
                WriteLog($"[Wheel] {context} examined '{candidate}' | type={candidateType} | eligible={acceptable}.");

                if (acceptable)
                {
                    selectedCandidate = candidate;
                    PrecisionSelectionExhausted = false;
                    WriteLog($"[Wheel] {context} selected '{candidate}' after {step + 1} controlled steps.");
                    return true;
                }
            }

            WriteLog($"[Wheel] {context}: step-by-step safety limit reached.");
            return false;
        }

        private static bool IsIgnoredSystem(string systemName)
        {
            return IgnoredSystems.Contains(NavigationHistory.NormalizeToken(systemName));
        }

        // ====================================================================
        // SELECTION SYSTEME
        // ====================================================================
        private static bool TrySelectEligibleSystem(out string selectedSystem)
        {
            selectedSystem = string.Empty;

            if (Navigation.AllKnownSystemsExhausted())
            {
                Navigation.BeginNewGameCycle();
                WriteLog("[Navigation] All known systems exhausted. Starting a new game cycle.");
            }

            bool accepted = false;

            if (WheelSelection)
            {
                if (string.IsNullOrWhiteSpace(ReadSelectedSystem()))
                {
                    WriteLog("[Navigation] No fresh system-selected event before wheel. Waiting before Attract navigation.");
                    if (!WaitFreshSystemSelectionEvent(SystemEventTimeoutMs))
                    {
                        MarkNavigationFailure();
                        return false;
                    }
                }

                accepted = TryWheelSelect(
                    (out string systemCandidate) =>
                    {
                        systemCandidate = ReadSelectedSystem();
                        return !string.IsNullOrWhiteSpace(systemCandidate);
                    },
                    systemName => !IsIgnoredSystem(systemName) &&
                                  Navigation.IsSystemEligible(systemName),
                    IsIgnoredSystem,
                    "system",
                    false,
                    out selectedSystem);
            }
            else
            {
                for (int attempt = 0; attempt < NormalSelectionAttempts && !accepted; attempt++)
                {
                    if (ShouldStopAttractMode())
                    {
                        return false;
                    }

                    if (!ScrollNormalWheel())
                    {
                        return false;
                    }

                    if (!InterruptibleDelay(NormalSelectionSettleMs))
                    {
                        return false;
                    }

                    string candidate = ReadSelectedSystem();
                    if (!IsIgnoredSystem(candidate) && !string.IsNullOrWhiteSpace(candidate) && Navigation.IsSystemEligible(candidate))
                    {
                        selectedSystem = candidate;
                        accepted = true;
                    }
                    else if (!string.IsNullOrWhiteSpace(candidate))
                    {
                        WriteLog($"[Navigation] System '{candidate}' was already opened recently. Trying another...");
                    }
                }
            }

            if (!accepted)
            {
                string currentSystemCandidate = ReadSelectedSystem();
                string rejectReason = GetSystemCandidateRejectReason(currentSystemCandidate);
                MarkNavigationFailure();
                WriteLog($"[Navigation] No eligible system found. No duplicate system was opened. | candidate='{currentSystemCandidate}' | reason='{rejectReason}' | file={DescribeSelectionFile(SystemFile)}");
            }
            else
            {
                LastNavigationFailureTicks = 0;
            }

            return accepted;
        }

        // ====================================================================
        // SELECTION JEU / DOSSIER
        // ====================================================================
        private static bool TrySelectFreshGame(
            string systemName,
            out string selectedRom,
            out string gameName,
            out bool isFolderSelection)
        {
            selectedRom = string.Empty;
            gameName = string.Empty;
            isFolderSelection = false;

            if (string.IsNullOrWhiteSpace(systemName))
            {
                return false;
            }

            PrecisionSelectionExhausted = false;

            bool ReadGameCandidate(out string candidate)
            {
                ReadSelectedGame(out string gameSystem, out string romPath, out string selectedGameName);

                if (string.IsNullOrWhiteSpace(romPath) ||
                    !IsExpectedGameContext(ReadSelectedSystem(), gameSystem, systemName))
                {
                    candidate = string.Empty;
                    return false;
                }

                candidate = romPath;
                TrackDiscoveredGame(romPath);
                return true;
            }

            Func<string, bool> isAcceptableRom = romPath =>
            {
                if (string.IsNullOrWhiteSpace(romPath) || IsParentFolderSelection(romPath))
                {
                    return false;
                }

                bool isFolder = IsFolderSelection(romPath);
                if (isFolder)
                {
                    if (IsSystemRomRoot(romPath) ||
                        (FolderActive && IsSameRomPath(romPath, ActiveFolderPath)))
                    {
                        return false;
                    }

                    return !VisitedFoldersForCurrentVisit.Contains(
                        NavigationHistory.NormalizeRomPath(romPath));
                }

                return !Navigation.HasGameBeenShown(systemName, romPath);
            };

            bool accepted = false;

            if (WheelSelection && ConsecutiveGameSelectionFailures > 0)
            {
                accepted = TryPrecisionGameSelect(
                    ReadGameCandidate,
                    isAcceptableRom,
                    $"game of {systemName}",
                    out selectedRom);
            }
            else if (WheelSelection)
            {
                accepted = TryWheelSelect(
                    ReadGameCandidate,
                    isAcceptableRom,
                    null,
                    $"game of {systemName}",
                    true,
                    out selectedRom);
            }
            else
            {
                for (int attempt = 0; attempt < NormalSelectionAttempts && !accepted; attempt++)
                {
                    if (ShouldStopAttractMode())
                    {
                        return false;
                    }

                    if (!ScrollNormalWheel())
                    {
                        return false;
                    }

                    if (!InterruptibleDelay(NormalSelectionSettleMs))
                    {
                        return false;
                    }

                    if (ReadGameCandidate(out selectedRom) && isAcceptableRom(selectedRom))
                    {
                        accepted = true;
                    }
                    else if (ReadGameCandidate(out selectedRom))
                    {
                        WriteLog($"[Navigation] Item '{selectedRom}' was already selected in this cycle. Trying another...");
                        selectedRom = string.Empty;
                    }
                }
            }

            // Cas des systèmes avec très peu de jeux : si la roue retombe
            // immédiatement sur l'élément précédent, on prend le suivant.
            if (accepted && IsSameRomPath(selectedRom, LastSelectedGameRom))
            {
                WriteLog($"[Wheel] landed again on '{selectedRom}'. Moving to the following item...");

                bool moved = TryMoveToNextCandidate(
                    ReadGameCandidate,
                    isAcceptableRom,
                    out selectedRom);

                if (!moved)
                {
                    return false;
                }

                if (!isAcceptableRom(selectedRom))
                {
                    selectedRom = string.Empty;
                    return false;
                }
            }

            if (!accepted || string.IsNullOrWhiteSpace(selectedRom))
            {
                selectedRom = string.Empty;
                gameName = string.Empty;
                isFolderSelection = false;
                return false;
            }

            // Dernière sécurité : la sélection doit exister réellement côté
            // EmulationStation et rester stable avant affichage ou Entrée.
            SelectionSnapshot gameSnapshot = GetStableSelectionSnapshot(400, 1500);
            bool stableGameConfirmed = gameSnapshot.View == SelectionView.GameList &&
                                       IsExpectedGameContext(gameSnapshot.SystemName, gameSnapshot.GameSystem, systemName) &&
                                       IsSameRomPath(gameSnapshot.RomPath, selectedRom);

            if (!stableGameConfirmed)
            {
                selectedRom = string.Empty;
                gameName = string.Empty;
                isFolderSelection = false;
                return false;
            }

            selectedRom = gameSnapshot.RomPath;
            gameName = gameSnapshot.GameName;
            isFolderSelection = gameSnapshot.IsFolderSelection();

            return true;
        }

        private static bool TryMoveToNextCandidate(
            WheelCandidateReader readCandidate,
            Func<string, bool> isCandidateAcceptable,
            out string selectedCandidate)
        {
            selectedCandidate = string.Empty;

            for (int step = 0; step < 6; step++)
            {
                if (!SendWheelPulse(NormalSelectionSettleMs))
                {
                    return false;
                }

                if (readCandidate(out string candidate) && isCandidateAcceptable(candidate))
                {
                    selectedCandidate = candidate;
                    return true;
                }
            }

            return false;
        }

        private static void PushFolderContext(string folderPath)
        {
            if (FolderActive && !string.IsNullOrWhiteSpace(ActiveFolderPath) &&
                !IsSameRomPath(ActiveFolderPath, folderPath))
            {
                ParentFolderPaths.Push(ActiveFolderPath);
            }

            FolderActive = true;
            ActiveFolderPath = folderPath;
            WriteLog($"[Navigation] Folder level={ParentFolderPaths.Count + 1} active='{ActiveFolderPath}'.");
        }

        private static bool EnterGameFolder(string folderPath, string systemName)
        {
            // Confirmer le dossier pendant que son événement est encore valide.
            SelectionSnapshot folderSnapshot = GetStableSelectionSnapshot(400, 1000);
            bool folderSelectionConfirmed = folderSnapshot.View == SelectionView.GameList &&
                                           !string.IsNullOrWhiteSpace(folderSnapshot.RomPath) &&
                                           IsExpectedGameContext(folderSnapshot.SystemName, folderSnapshot.GameSystem, systemName) &&
                                           IsSameRomPath(folderSnapshot.RomPath, folderPath) &&
                                           folderSnapshot.IsFolderSelection();

            if (!folderSelectionConfirmed)
            {
                WriteLog($"[Navigation] Folder Enter aborted: stable view is {folderSnapshot.View}/{folderSnapshot.GameSystem}/{folderSnapshot.RomPath}, expected folder '{folderPath}'.");
                return false;
            }

            if (ShouldStopAttractMode())
            {
                return false;
            }

            VisitedFoldersForCurrentVisit.Add(NavigationHistory.NormalizeRomPath(folderPath));

            // L'ancienne sélection n'est invalidée qu'après la confirmation, puis
            // l'événement suivant doit prouver que la vue est dans ce dossier.
            InvalidateGameSelection($"before entering folder '{folderPath}'");
            ushort enterVirtualKey = GetVirtualKey(EnterKey, 0x58);
            WriteLog($"Opening folder '{folderSnapshot.GameName}' in '{systemName}' | path='{folderPath}' (VK: 0x{enterVirtualKey:X2})...");
            InputSimulator.SendKey(enterVirtualKey);

            if (!InterruptibleDelay(FolderTransitionMs))
            {
                return false;
            }

            if (WaitForFolderLoad(folderPath, systemName))
            {
                return true;
            }

            if (IsAttractModeActive)
            {
                WriteLog($"[Navigation] Folder '{folderPath}' did not produce a usable selection. Returning to the parent list.");
                ushort exitVirtualKey = GetVirtualKey(ExitKey, 0x5A);
                InputSimulator.SendKey(exitVirtualKey);
                InterruptibleDelay(FolderTransitionMs);
            }

            return false;
        }

        private static bool WaitForFolderLoad(string folderPath, string systemName)
        {
            long deadlineTicks = Environment.TickCount64 + FolderLoadTimeoutMs;
            int probeCount = 0;

            while (Environment.TickCount64 < deadlineTicks)
            {
                if (ShouldStopAttractMode())
                {
                    return false;
                }

                SelectionSnapshot snapshot = GetStableSelectionSnapshot(400, 1200);
                if (snapshot.View == SelectionView.GameList &&
                    snapshot.HasGameEvent &&
                    IsExpectedGameContext(snapshot.SystemName, snapshot.GameSystem, systemName) &&
                    IsPathInsideFolder(snapshot.RomPath, folderPath))
                {
                    WriteLog($"[Navigation] Folder loaded: '{folderPath}' | selection='{snapshot.RomPath}'.");
                    return true;
                }

                if (probeCount < SystemProbeAttempts)
                {
                    if (!SendWheelPulse(SystemProbeDelayMs))
                    {
                        return false;
                    }

                    probeCount++;
                }
                else if (!InterruptibleDelay(SystemProbeDelayMs))
                {
                    return false;
                }
            }

            WriteLog($"[Navigation] Timeout waiting for folder '{folderPath}' after {probeCount} wheel probes.");
            return false;
        }

        private static bool ExitFolder()
        {
            if (ShouldStopAttractMode())
            {
                return false;
            }

            ushort exitVirtualKey = GetVirtualKey(ExitKey, 0x5A);
            WriteLog($"Leaving folder '{ActiveFolderPath}' (VK: 0x{exitVirtualKey:X2})...");
            InputSimulator.SendKey(exitVirtualKey);

            // Conserver le dernier événement comme preuve que nous sommes toujours
            // dans une liste de jeux. La prochaine molette produira la sélection
            // de la liste parente ; le jeu du dossier est déjà marqué comme affiché.
            if (ParentFolderPaths.Count > 0)
            {
                ActiveFolderPath = ParentFolderPaths.Pop();
                FolderActive = true;
            }
            else
            {
                ActiveFolderPath = string.Empty;
                FolderActive = false;
            }

            WriteLog($"[Navigation] Folder level={ParentFolderPaths.Count + (FolderActive ? 1 : 0)} active='{ActiveFolderPath}'.");
            return InterruptibleDelay(FolderTransitionMs);
        }

        private static bool ExitSystem()
        {
            if (ShouldStopAttractMode())
            {
                return false;
            }

            ushort exitVirtualKey = GetVirtualKey(ExitKey, 0x5A);
            WriteLog($"Returning to system list (VK: 0x{exitVirtualKey:X2})...");
            InputSimulator.SendKey(exitVirtualKey);
            StartSelectionEpoch("after returning to system list");

            GamesCountInCurrentSystem = 0;
            ResetCurrentVisitGameTracking();
            FolderActive = false;
            ActiveFolderPath = string.Empty;
            WaitingForGameListLoad = false;
            PendingSystemLoad = string.Empty;
            GameListContextActive = false;
            OpenGameSystem = string.Empty;
            PendingSystemEnterLocal = DateTime.MinValue;

            return InterruptibleDelay(MenuTransitionMs);
        }

        private static bool DisplayGame(string systemName, string romPath, string gameName)
        {
            ConsecutiveGameSelectionFailures = 0;
            PrecisionSelectionExhausted = false;
            GamesCountInCurrentSystem++;
            TrackDisplayedGame(romPath);
            WriteLog($"Presenting game: '{gameName}' ({systemName})");

            long startedTicks = Environment.TickCount64;
            int durationMs = Math.Max(1000, GameDisplayDelay * 1000);
            WriteLog($"Display delay started: {durationMs} ms");

            bool completed = InterruptibleDelay(durationMs, elapsed =>
            {
                int second = (elapsed / 1000) + 1;
                WriteConsole($"[Progress] '{gameName}': {second}/{GameDisplayDelay}s");
                return true;
            });

            long elapsedMs = Environment.TickCount64 - startedTicks;
            if (completed)
            {
                WriteLog($"Display completed after {elapsedMs} ms: '{gameName}' ({systemName})");
            }
            else
            {
                WriteLog($"Display interrupted after {elapsedMs} ms: {LastStopReason}");
            }

            return completed;
        }

        private static void ExecuteAttractModeCycle()
        {
            if (!CanRetryNavigation())
            {
                return;
            }

            // Après une navigation manuelle, seul le contexte interne est remis
            // à zéro. Les fichiers EmulationStation restent valides : le plus
            // récent des deux détermine si la vue affichée est système ou jeux.
            if (UserNavigationInvalidated)
            {
                UserNavigationInvalidated = false;
                WaitingForGameListLoad = false;
                PendingSystemLoad = string.Empty;
                FolderActive = false;
                ActiveFolderPath = string.Empty;
                GameListContextActive = false;
                OpenGameSystem = string.Empty;
                PendingSystemEnterLocal = DateTime.MinValue;
                SelectionOnlyAfterUtc = DateTime.MinValue;
                SystemSelectionInvalidatedAt = DateTime.MinValue;
                GameSelectionInvalidatedAt = DateTime.MinValue;
                ResetCurrentVisitGameTracking();
            }

            if (WaitingForGameListLoad)
            {
                string expectedSystem = PendingSystemLoad;
                WaitingForGameListLoad = false;
                PendingSystemLoad = string.Empty;

                if (!WaitForGameSystemLoad(expectedSystem))
                {
                    if (!IsAttractModeActive)
                    {
                        return;
                    }

                    MarkGameListLoadFailure();
                    SelectionSnapshot failureSnapshot = GetStableSelectionSnapshot(400, 1200);

                    // Exit n'est envoyé que si une liste de jeux est réellement
                    // confirmée. Dans le picker ou une vue inconnue, toute touche
                    // supplémentaire pourrait nous emmener dans un autre système.
                    if (failureSnapshot.View == SelectionView.GameList)
                    {
                        ExitSystem();
                    }
                    else
                    {
                        WriteLog($"[Navigation] No Exit sent after load failure: view={failureSnapshot.View}/{failureSnapshot.SystemName}/{failureSnapshot.GameSystem}.");
                    }

                    return;
                }
            }

            // Le contexte interne est prioritaire sur les fichiers si l'assistant vient
            // d'ouvrir un système ou un dossier. Sans cela, l'absence temporaire
            // de game-selected.txt faisait croire à la liste système, donc une
            // nouvelle touche Entrée était envoyée dans une liste de jeux.
            bool isInsideGameList;
            string currentSystem;

            if ((GameListContextActive || FolderActive) &&
                !string.IsNullOrWhiteSpace(OpenGameSystem))
            {
                isInsideGameList = true;
                currentSystem = OpenGameSystem;
            }
            else
            {
                isInsideGameList = CheckIfInsideGameList(out currentSystem);
            }

            if (isInsideGameList)
            {
                ReadSelectedGame(out string gameSys, out string displayedRom, out string displayedGameName);
                WriteLog($"[Navigation] Detected game list | System: {currentSystem} | Game: '{displayedGameName}' | system-file={DescribeSelectionFile(SystemFile)} | game-file={DescribeSelectionFile(GameFile)}");
            }
            else
            {
                SelectionSnapshot currentSnapshot = GetSelectionSnapshot();
                if (currentSnapshot.View == SelectionView.SystemPicker && !string.IsNullOrWhiteSpace(currentSystem))
                {
                    WriteLog($"[Navigation] Detected system picker | System: {currentSystem} | system-file={DescribeSelectionFile(SystemFile)} | game-file={DescribeSelectionFile(GameFile)}");
                }
                else
                {
                    WriteLog($"[Navigation] View unknown - waiting for a fresh EmulationStation event. | system-file={DescribeSelectionFile(SystemFile)} | game-file={DescribeSelectionFile(GameFile)}");
                }
            }

            if (!isInsideGameList)
            {
                WriteLog("Navigating through systems list...");

                if (!TrySelectEligibleSystem(out string detectedSystem))
                {
                    return;
                }

                if (ShouldStopAttractMode())
                {
                    return;
                }

                // L'exemple AHK relit toujours la vue avant d'appuyer sur Entrée.
                // Ici, la vue doit être stabilisée depuis les scripts ES.
                SelectionSnapshot systemSnapshot = GetStableSelectionSnapshot(400, 1600);
                if (systemSnapshot.View != SelectionView.SystemPicker ||
                    string.IsNullOrWhiteSpace(systemSnapshot.SystemName))
                {
                    WriteLog($"[Navigation] Enter aborted: no stable system is visible. Last view={systemSnapshot.View}/{systemSnapshot.SystemName}/{systemSnapshot.GameSystem}, initial wheel candidate='{detectedSystem}'.");
                    return;
                }

                if (IsIgnoredSystem(systemSnapshot.SystemName) || !Navigation.IsSystemEligible(systemSnapshot.SystemName))
                {
                    WriteLog($"[Navigation] Enter aborted: stable system '{systemSnapshot.SystemName}' is ignored or was opened recently.");
                    return;
                }

                if (!string.Equals(systemSnapshot.SystemName, detectedSystem, StringComparison.OrdinalIgnoreCase))
                {
                    WriteLog($"[Navigation] Wheel candidate changed from '{detectedSystem}' to stable visible system '{systemSnapshot.SystemName}'. Using the stable selection.");
                }

                // Le système réellement stable à l'écran est toujours prioritaire
                // sur le candidat capturé quelques millisecondes plus tôt.
                detectedSystem = systemSnapshot.SystemName;

                WriteLog($"System selected: '{detectedSystem}'. Entering the system...");
                ushort enterVirtualKey = GetVirtualKey(EnterKey, 0x58);
                WriteLog($"Pressing entry key '{EnterKey}' (VK: 0x{enterVirtualKey:X2})...");

                PendingSystemEnterLocal = DateTime.Now;
                InvalidateGameSelection($"before entering system '{detectedSystem}'");
                InputSimulator.SendKey(enterVirtualKey);
                Navigation.MarkSystemOpened(detectedSystem);
                LastSelectedSystem = detectedSystem;
                LastSelectedGameRom = string.Empty;
                GamesCountInCurrentSystem = 0;
                ConsecutiveGameSelectionFailures = 0;
                ResetCurrentVisitGameTracking();
                FolderActive = false;
                ActiveFolderPath = string.Empty;
                WaitingForGameListLoad = true;
                PendingSystemLoad = detectedSystem;
                LastNavigationFailureTicks = 0;

                return;
            }

            // Nous sommes dans une liste de jeux, éventuellement dans un sous-dossier.
            if (FolderActive)
            {
                if (!TrySelectFreshGame(
                    currentSystem,
                    out string folderGameRom,
                    out string folderGameName,
                    out bool folderGameIsFolder))
                {
                    RegisterGameSelectionFailure(currentSystem, true);
                    return;
                }

                if (folderGameIsFolder)
                {
                    WriteLog($"Wheel selected nested folder '{folderGameName}' in '{currentSystem}'.");
                    if (!EnterGameFolder(folderGameRom, currentSystem))
                    {
                        RegisterGameSelectionFailure(currentSystem, true);
                        return;
                    }

                    PushFolderContext(folderGameRom);
                    return;
                }

                if (string.IsNullOrWhiteSpace(folderGameRom))
                {
                    RegisterGameSelectionFailure(currentSystem, true);
                    return;
                }

                Navigation.MarkGameAsShown(currentSystem, folderGameRom);
                LastSelectedGameRom = folderGameRom;

                if (!DisplayGame(currentSystem, folderGameRom, folderGameName))
                {
                    return;
                }

                if (!ExitFolder())
                {
                    return;
                }

                if (GamesCountInCurrentSystem >= MaxGamesPerSystem)
                {
                    if (!ExitSystem())
                    {
                        return;
                    }
                }

                return;
            }

            WriteLog($"Searching for a game in '{currentSystem}'... (Game {GamesCountInCurrentSystem + 1}/{Math.Max(1, MaxGamesPerSystem)})");

            if (!TrySelectFreshGame(
                currentSystem,
                out string selectedRom,
                out string selectedGameName,
                out bool isFolder))
            {
                RegisterGameSelectionFailure(currentSystem, false);
                return;
            }

            if (isFolder)
            {
                WriteLog($"Wheel selected folder '{selectedGameName}' in '{currentSystem}'.");

                if (!EnterGameFolder(selectedRom, currentSystem))
                {
                    RegisterGameSelectionFailure(currentSystem, false);
                    return;
                }

                PushFolderContext(selectedRom);

                if (!TrySelectFreshGame(
                    currentSystem,
                    out string folderGameRom,
                    out string folderGameName,
                    out bool folderGameIsFolder))
                {
                    RegisterGameSelectionFailure(currentSystem, true);
                    return;
                }

                if (folderGameIsFolder)
                {
                    WriteLog($"Wheel selected nested folder '{folderGameName}' in '{currentSystem}'.");
                    if (!EnterGameFolder(folderGameRom, currentSystem))
                    {
                        RegisterGameSelectionFailure(currentSystem, true);
                        return;
                    }

                    PushFolderContext(folderGameRom);
                    return;
                }

                if (string.IsNullOrWhiteSpace(folderGameRom))
                {
                    RegisterGameSelectionFailure(currentSystem, true);
                    return;
                }

                Navigation.MarkGameAsShown(currentSystem, folderGameRom);
                LastSelectedGameRom = folderGameRom;

                if (!DisplayGame(currentSystem, folderGameRom, folderGameName))
                {
                    return;
                }

                if (!ExitFolder())
                {
                    return;
                }

                if (GamesCountInCurrentSystem >= MaxGamesPerSystem)
                {
                    if (!ExitSystem())
                    {
                        return;
                    }
                }

                return;
            }

            Navigation.MarkGameAsShown(currentSystem, selectedRom);
            LastSelectedGameRom = selectedRom;

            if (!DisplayGame(currentSystem, selectedRom, selectedGameName))
            {
                return;
            }

            if (GamesCountInCurrentSystem >= MaxGamesPerSystem)
            {
                if (!ExitSystem())
                {
                    return;
                }
            }
        }
    }
}