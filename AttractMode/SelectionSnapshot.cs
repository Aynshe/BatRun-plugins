#nullable disable
using System;

namespace RetroBatAttractMode
{
    public enum SelectionView
    {
        Unknown = 0,
        SystemPicker = 1,
        GameList = 2
    }

    /// <summary>
    /// Photographie de l'état EmulationStation produite par les scripts
    /// system-selected / game-selected.
    ///
    /// Ce type n'utilise pas seulement le contenu des fichiers : il compare
    /// aussi leur dernière écriture avec le contexte interne d'Attract Mode.
    /// Une sélection obsolète ou instable ne peut donc plus être utilisée pour
    /// envoyer EnterKey ou ExitKey.
    /// </summary>
    public sealed class SelectionSnapshot
    {
        public SelectionView View { get; private set; }

        public string SystemName { get; private set; } = string.Empty;
        public string GameSystem { get; private set; } = string.Empty;
        public string RomPath { get; private set; } = string.Empty;
        public string GameName { get; private set; } = string.Empty;

        public string RawSystem { get; private set; } = string.Empty;
        public string RawGame { get; private set; } = string.Empty;

        public bool HasSystemEvent { get; private set; }
        public bool HasGameEvent { get; private set; }

        public DateTime SystemStampUtc { get; private set; } = DateTime.MinValue;
        public DateTime GameStampUtc { get; private set; } = DateTime.MinValue;

        public static SelectionSnapshot Unknown()
        {
            return new SelectionSnapshot
            {
                View = SelectionView.Unknown
            };
        }

        public bool IsFolderSelection()
        {
            return Program.IsFolderSelection(RomPath);
        }

        public string Signature()
        {
            return string.Join("|",
                View,
                SystemName,
                GameSystem,
                RomPath,
                GameName,
                HasSystemEvent,
                HasGameEvent,
                SystemStampUtc.Ticks,
                GameStampUtc.Ticks);
        }

        public static SelectionSnapshot Create(
            SelectionView view,
            string systemName,
            string gameSystem,
            string romPath,
            string gameName,
            string rawSystem,
            string rawGame,
            bool hasSystemEvent,
            bool hasGameEvent,
            DateTime systemStampUtc,
            DateTime gameStampUtc)
        {
            return new SelectionSnapshot
            {
                View = view,
                SystemName = systemName ?? string.Empty,
                GameSystem = gameSystem ?? string.Empty,
                RomPath = romPath ?? string.Empty,
                GameName = gameName ?? string.Empty,
                RawSystem = rawSystem ?? string.Empty,
                RawGame = rawGame ?? string.Empty,
                HasSystemEvent = hasSystemEvent,
                HasGameEvent = hasGameEvent,
                SystemStampUtc = systemStampUtc,
                GameStampUtc = gameStampUtc
            };
        }
    }
}