#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace RetroBatAttractMode
{
    /// <summary>
    /// Historique de navigation en mémoire.
    ///
    /// Règles retenues :
    /// - un système reste interdit tant que X autres systèmes distincts n'ont pas été ouverts ;
    /// - un jeu n'est pas réaffiché dans le même système pendant le cycle courant ;
    /// - si tous les systèmes connus sont épuisés, un nouveau cycle est autorisé.
    ///
    /// Les historique sont conservés en mémoire uniquement : ils ne survivent pas
    /// à un redémarrage du processus.
    /// </summary>
    public sealed class NavigationHistory
    {
        private Queue<string> _recentSystems = new Queue<string>();
        private readonly HashSet<string> _recentSystemsSet =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<string> _knownSystems =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<string> _exhaustedSystems =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, HashSet<string>> _shownGamesBySystem =
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Nombre d'autres systèmes distincts à ouvrir avant qu'un système
        /// déjà ouvert redevienne éligible.
        /// </summary>
        public int MinSystemsBeforeRepeat { get; set; }

        /// <summary>
        /// Nombre de systèmes distincts découverts depuis le démarrage.
        /// </summary>
        public int KnownSystemCount => _knownSystems.Count;

        public static string NormalizeToken(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            return value.Trim().ToLowerInvariant();
        }

        public static string NormalizeRomPath(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            return value.Trim().Trim('"').Trim().TrimEnd('\\', '/').Replace('/', '\\').ToLowerInvariant();
        }

        public bool IsSystemEligible(string system)
        {
            string key = NormalizeToken(system);
            if (key.Length == 0)
            {
                return false;
            }

            return !_recentSystemsSet.Contains(key);
        }

        /// <summary>
        /// Enregistre un système réellement ouvert.
        /// </summary>
        public bool MarkSystemOpened(string system)
        {
            string key = NormalizeToken(system);
            if (key.Length == 0)
            {
                return false;
            }

            _knownSystems.Add(key);
            RemoveFromRecentQueue(key);
            _recentSystems.Enqueue(key);
            _recentSystemsSet.Add(key);

            int effectiveRepeat = EffectiveRepeat;
            while (_recentSystems.Count > effectiveRepeat)
            {
                DequeueRecent();
            }

            return true;
        }

        /// <summary>
        /// Effectif calculé de la mémoire système. Il est borné à N-1 systèmes
        /// découverts afin d'éviter un blocage si le nombre de systèmes disponibles
        /// est plus petit que la valeur configurée.
        /// </summary>
        public int EffectiveRepeat
        {
            get
            {
                if (_knownSystems.Count > 1)
                {
                    return Math.Max(0, Math.Min(MinSystemsBeforeRepeat, _knownSystems.Count - 1));
                }

                // Même lorsqu'un seul système est connu, on évite au minimum de
                // l'ouvrir deux fois de suite tant que la config demande un délai.
                return Math.Min(1, Math.Max(0, MinSystemsBeforeRepeat));
            }
        }

        public bool HasGameBeenShown(string system, string romPath)
        {
            string systemKey = NormalizeToken(system);
            string gameKey = NormalizeRomPath(romPath);

            if (systemKey.Length == 0 || gameKey.Length == 0)
            {
                return false;
            }

            return _shownGamesBySystem.TryGetValue(systemKey, out HashSet<string> games) &&
                   games.Contains(gameKey);
        }

        public bool MarkGameAsShown(string system, string romPath)
        {
            string systemKey = NormalizeToken(system);
            string gameKey = NormalizeRomPath(romPath);

            if (systemKey.Length == 0 || gameKey.Length == 0)
            {
                return false;
            }

            if (!_shownGamesBySystem.TryGetValue(systemKey, out HashSet<string> games))
            {
                games = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _shownGamesBySystem[systemKey] = games;
            }

            games.Add(gameKey);
            return true;
        }

        public int ShownGameCount(string system)
        {
            string systemKey = NormalizeToken(system);
            if (systemKey.Length == 0)
            {
                return 0;
            }

            return _shownGamesBySystem.TryGetValue(systemKey, out HashSet<string> games)
                ? games.Count
                : 0;
        }

        public void MarkSystemGamesExhausted(string system)
        {
            string systemKey = NormalizeToken(system);
            if (systemKey.Length != 0)
            {
                _exhaustedSystems.Add(systemKey);
            }
        }

        public bool AllKnownSystemsExhausted()
        {
            return _knownSystems.Count > 0 &&
                   _exhaustedSystems.Count >= _knownSystems.Count &&
                   _exhaustedSystems.IsSubsetOf(_knownSystems);
        }

        public void BeginNewGameCycle()
        {
            _shownGamesBySystem.Clear();
            _exhaustedSystems.Clear();
        }

        private void DequeueRecent()
        {
            if (_recentSystems.Count == 0)
            {
                return;
            }

            string oldest = _recentSystems.Dequeue();
            _recentSystemsSet.Remove(oldest);
        }

        private void RemoveFromRecentQueue(string system)
        {
            if (!_recentSystemsSet.Contains(system))
            {
                return;
            }

            _recentSystemsSet.Remove(system);
            Queue<string> remaining = new Queue<string>();
            while (_recentSystems.Count > 0)
            {
                string current = _recentSystems.Dequeue();
                if (!string.Equals(current, system, StringComparison.OrdinalIgnoreCase))
                {
                    remaining.Enqueue(current);
                }
            }

            _recentSystems = new Queue<string>(remaining);
        }
    }
}