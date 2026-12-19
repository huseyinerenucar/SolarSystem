using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

/// <summary>Stage 2.4: the save header, version checks and save slots, without a running game.</summary>
public class SaveFormatTests
{
    const int Magic = 0x56415353; // "SSAV"

    static byte[] Write(Action<SaveWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var w = new SaveWriter(buffer))
            body(w);
        return buffer.ToArray();
    }

    /// <summary>The start of a version 6 save: magic, version, header block, then filler blocks.</summary>
    static byte[] Version6(double gameTime, long ticks, string scene, string build, string label, int version = 6) =>
        Write(w =>
        {
            w.Write(Magic);
            w.Write(version);
            w.Block(b =>
            {
                b.Write(gameTime);
                b.Write(ticks);
                b.Write(scene);
                b.Write(build);
                b.Write(label);
            });
            w.Block(b => b.Write(123L)); // stands in for the rest; the header reader must not need it
        });

    [Test]
    public void HeaderComesBackFromTheStartOfTheSave()
    {
        var date = new DateTime(2026, 12, 13, 10, 30, 0, DateTimeKind.Utc);
        SaveHeader h = GameSave.ReadHeader(Version6(86400.5, date.Ticks, "Solar System", "0.1", "quicksave"));
        Assert.AreEqual(6, h.version);
        Assert.AreEqual(86400.5, h.gameTime);
        Assert.AreEqual(date, h.savedUtc);
        Assert.AreEqual(DateTimeKind.Utc, h.savedUtc.Value.Kind);
        Assert.AreEqual("Solar System", h.scene);
        Assert.AreEqual("0.1", h.build);
        Assert.AreEqual("quicksave", h.label);
    }

    [Test]
    public void UnknownDateAndNamesStayUnknown()
    {
        SaveHeader h = GameSave.ReadHeader(Version6(0, 0, null, null, null));
        Assert.IsNull(h.savedUtc);
        Assert.IsNull(h.scene);
        Assert.IsNull(h.label);
    }

    [Test]
    public void Version5HeaderComesFromTheClock()
    {
        byte[] save = Write(w =>
        {
            w.Write(Magic);
            w.Write(5);
            w.Block(b =>
            {
                b.Write(1000.0); // epoch
                b.Write(250L); // ticks
                b.Write(0.02); // step
                b.Write(0); // the rest of the clock is not read
            });
        });
        SaveHeader h = GameSave.ReadHeader(save);
        Assert.AreEqual(5, h.version);
        Assert.AreEqual(1000.0 + 250 * 0.02, h.gameTime);
        Assert.IsNull(h.savedUtc);
        Assert.IsNull(h.scene);
        Assert.IsNull(h.build);
    }

    [Test]
    public void NewerOlderAndForeignFilesAreRefused()
    {
        var newer = Assert.Throws<InvalidDataException>(() =>
            GameSave.ReadHeader(Version6(0, 0, null, null, null, GameSave.Version + 1)));
        StringAssert.Contains("newer build", newer.Message);
        var older = Assert.Throws<InvalidDataException>(() =>
            GameSave.ReadHeader(Version6(0, 0, null, null, null, GameSave.OldestReadable - 1)));
        StringAssert.Contains("too old", older.Message);
        Assert.Throws<InvalidDataException>(() => GameSave.ReadHeader(Write(w => { w.Write(0x12345678); w.Write(6); })));
        Assert.Throws<InvalidDataException>(() => GameSave.ReadHeader(new byte[0]));
    }

    [Test]
    public void DamagedHeadersAreRefused()
    {
        byte[] good = Version6(1, DateTime.UtcNow.Ticks, "a", "b", "c");
        // Cut inside the header block.
        Assert.Throws<InvalidDataException>(() => GameSave.ReadHeader(good.Take(14).ToArray()));
        // A header length far beyond any header: refused before reading it.
        byte[] huge = Write(w => { w.Write(Magic); w.Write(6); w.Write(int.MaxValue); });
        StringAssert.Contains("header length", Assert.Throws<InvalidDataException>(() => GameSave.ReadHeader(huge)).Message);
        byte[] negative = Write(w => { w.Write(Magic); w.Write(6); w.Write(-5); });
        Assert.Throws<InvalidDataException>(() => GameSave.ReadHeader(negative));
        // A date outside DateTime's range.
        Assert.Throws<InvalidDataException>(() => GameSave.ReadHeader(Version6(0, -1, null, null, null)));
    }

    // ---- Slots --------------------------------------------------------------------------

    string folder;

    [SetUp]
    public void MakeFolder() => folder = Path.Combine(Path.GetTempPath(), "SaveFormatTests-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void RemoveFolder()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
    }

    [Test]
    public void SlotNamesAreSafeFileNames()
    {
        Assert.IsTrue(SaveSlots.IsValidName("quicksave"));
        Assert.IsTrue(SaveSlots.IsValidName("Base 2_a-b"));
        Assert.IsTrue(SaveSlots.IsValidName("Ay üssü"));
        Assert.IsFalse(SaveSlots.IsValidName(""));
        Assert.IsFalse(SaveSlots.IsValidName(" lead"));
        Assert.IsFalse(SaveSlots.IsValidName("../escape"));
        Assert.IsFalse(SaveSlots.IsValidName("a/b"));
        Assert.IsFalse(SaveSlots.IsValidName("con:"));
        Assert.IsFalse(SaveSlots.IsValidName(new string('a', 65)));
        Assert.Throws<ArgumentException>(() => new SaveSlots(folder).PathOf("..\\x"));
    }

    [Test]
    public void WriteKeepsThePreviousSaveAsBackup()
    {
        var slots = new SaveSlots(folder);
        byte[] first = Version6(1, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks, "s", "b", "first");
        byte[] second = Version6(2, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc).Ticks, "s", "b", "second");
        Assert.IsFalse(slots.Exists("one"));
        slots.Write("one", first);
        Assert.IsTrue(slots.Exists("one"));
        Assert.IsFalse(File.Exists(slots.BackupOf("one")));
        slots.Write("one", second);
        CollectionAssert.AreEqual(second, slots.Read("one"));
        CollectionAssert.AreEqual(first, slots.Read("one", backup: true));
        slots.Write("one", first);
        CollectionAssert.AreEqual(second, slots.Read("one", backup: true), "the backup is the save just replaced");
        Assert.AreEqual("first", slots.ReadHeader("one").label);
        Assert.IsFalse(Directory.GetFiles(folder).Any(f => f.EndsWith(".tmp")), "a temporary file was left behind");
        slots.Delete("one");
        Assert.IsFalse(slots.Exists("one"));
        Assert.IsFalse(File.Exists(slots.BackupOf("one")));
    }

    [Test]
    public void ListShowsNewestFirstAndDamagedSaves()
    {
        var slots = new SaveSlots(folder);
        Assert.AreEqual(0, slots.List().Count, "a missing folder lists nothing");
        slots.Write("old", Version6(1, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks, "s", "b", null));
        slots.Write("new", Version6(2, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc).Ticks, "s", "b", null));
        slots.Write("new", Version6(3, new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc).Ticks, "s", "b", null)); // leaves a backup
        File.WriteAllBytes(Path.Combine(folder, "broken" + SaveSlots.Extension), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(folder, "bad name!" + SaveSlots.Extension), new byte[0]);

        var list = slots.List();
        Assert.AreEqual(3, list.Count, "backups and bad names are not slots");
        var readable = list.Where(e => e.Readable).Select(e => e.slot).ToArray();
        CollectionAssert.AreEqual(new[] { "new", "old" }, readable);
        Assert.AreEqual(3.0, list.First(e => e.slot == "new").header.gameTime);
        var broken = list.Single(e => e.slot == "broken");
        Assert.IsFalse(broken.Readable);
        Assert.IsNotNull(broken.error);
    }
}
