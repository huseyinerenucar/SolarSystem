using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// Save files in a folder: one <c>.sav</c> file per named slot, written through a temporary
/// file, with the file it replaced kept as <c>.bak</c>. A list reads only each file's header.
/// Stage 2.4; the save and load menu comes with the main menu.
/// </summary>
public sealed class SaveSlots
{
    public const string Extension = ".sav";
    public const string BackupExtension = ".bak";
    public const string QuickSlot = "quicksave";

    /// <summary>A slot in a list: its header, or why it could not be read.</summary>
    public readonly struct Entry
    {
        public readonly string slot;
        public readonly string path;
        public readonly DateTime writtenUtc;
        public readonly SaveHeader header;
        public readonly string error;

        public Entry(string slot, string path, DateTime writtenUtc, SaveHeader header, string error)
        {
            this.slot = slot;
            this.path = path;
            this.writtenUtc = writtenUtc;
            this.header = header;
            this.error = error;
        }

        public bool Readable => header != null;
    }

    public string Directory { get; }

    public SaveSlots(string directory)
    {
        if (string.IsNullOrEmpty(directory))
            throw new ArgumentException("No save folder.", nameof(directory));
        Directory = directory;
    }

    /// <summary>The player's save folder: <c>Saves</c> under <see cref="Application.persistentDataPath"/>.</summary>
    public static SaveSlots Default => new(Path.Combine(Application.persistentDataPath, "Saves"));

    /// <summary>Letters, digits, space, '-' and '_', 1–64 characters: safe as a file name everywhere.</summary>
    public static bool IsValidName(string slot)
    {
        if (string.IsNullOrWhiteSpace(slot) || slot.Length > 64 || slot != slot.Trim())
            return false;
        foreach (char c in slot)
            if (!(char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_'))
                return false;
        return true;
    }

    public string PathOf(string slot)
    {
        if (!IsValidName(slot))
            throw new ArgumentException($"'{slot}' is not a valid save slot name.", nameof(slot));
        return Path.Combine(Directory, slot + Extension);
    }

    public string BackupOf(string slot) => PathOf(slot) + BackupExtension;

    public bool Exists(string slot) => File.Exists(PathOf(slot));

    /// <summary>Write a save to a slot; the save it replaces becomes the slot's backup.</summary>
    public void Write(string slot, byte[] save)
    {
        if (save == null)
            throw new ArgumentNullException(nameof(save));
        string path = PathOf(slot);
        System.IO.Directory.CreateDirectory(Directory);
        GameSave.WriteFile(path, save, BackupOf(slot));
    }

    /// <summary>The bytes of a slot's save (or of its backup). Nothing is checked here: a load checks the whole save.</summary>
    public byte[] Read(string slot, bool backup = false) => GameSave.ReadFile(backup ? BackupOf(slot) : PathOf(slot));

    /// <summary>The header of a slot's save, read from the start of the file only.</summary>
    public SaveHeader ReadHeader(string slot, bool backup = false)
    {
        using FileStream stream = File.OpenRead(backup ? BackupOf(slot) : PathOf(slot));
        return GameSave.ReadHeader(stream);
    }

    /// <summary>Remove a slot and its backup.</summary>
    public void Delete(string slot)
    {
        File.Delete(PathOf(slot));
        File.Delete(BackupOf(slot));
    }

    /// <summary>Every slot in the folder, newest first; damaged saves are listed with their error.</summary>
    public List<Entry> List()
    {
        var entries = new List<Entry>();
        if (!System.IO.Directory.Exists(Directory))
            return entries;
        foreach (string path in System.IO.Directory.GetFiles(Directory, "*" + Extension))
        {
            string slot = Path.GetFileNameWithoutExtension(path);
            if (!IsValidName(slot))
                continue;
            DateTime written = File.GetLastWriteTimeUtc(path);
            try
            {
                using FileStream stream = File.OpenRead(path);
                entries.Add(new Entry(slot, path, written, GameSave.ReadHeader(stream), null));
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                entries.Add(new Entry(slot, path, written, null, e.Message));
            }
        }
        entries.Sort((a, b) =>
        {
            DateTime ta = a.header?.savedUtc ?? a.writtenUtc, tb = b.header?.savedUtc ?? b.writtenUtc;
            int c = tb.CompareTo(ta);
            return c != 0 ? c : string.CompareOrdinal(a.slot, b.slot);
        });
        return entries;
    }
}
