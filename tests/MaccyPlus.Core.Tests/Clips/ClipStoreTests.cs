using System.Security.Cryptography;

namespace MaccyPlus.Core.Tests;

public sealed class ClipStoreTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory().FullName;
    private readonly TestProtector protector = new();
    private readonly TestLog log = new();

    [Fact]
    public void DeleteReportsFailureWhenMetadataIsGoneButThePayloadIsStillPresent()
    {
        var settings = new SettingsStore(folder, new TestLog());
        var store = new ClipStore(folder, new TestProtector(), new TestLog());
        using var history = new History(store, settings, TimeProvider.System, new TestLog());
        var clip = history.Add([ClipContent.OfText(new string('a', 70_000))]);
        var payload = Assert.Single(Directory.GetFiles(folder, "*.data"));
        File.Move(payload, payload + ".held");
        Directory.CreateDirectory(payload);

        Assert.False(history.Delete(clip.Id));
        Assert.Empty(history.Items);
        Assert.Empty(Directory.GetFiles(folder, "*.clip"));
        Assert.Single(Directory.GetFiles(folder, "*.clip.deleting"));

        Directory.Delete(payload);
        File.Move(payload + ".held", payload);
        var reopened = new ClipStore(folder, new TestProtector(), new TestLog());
        Assert.Empty(reopened.Load());
        Assert.False(File.Exists(payload));
        Assert.Empty(Directory.GetFiles(folder, "*.clip.deleting"));
    }

    [Fact]
    public void DamagedClipAndItsPotentialPayloadSurviveSubsequentLoads()
    {
        var store = new ClipStore(folder, protector, log);
        var clip = MakeClip(3);
        store.Save(clip);
        var bad = Path.Combine(folder, $"{Guid.NewGuid():N}.clip");
        File.WriteAllText(bad, "invented invalid data");
        var orphan = Path.Combine(folder, $"{Guid.NewGuid():N}.data");
        File.WriteAllText(orphan, "invented orphan");
        Assert.Equal(clip.Id, Assert.Single(store.Load()).Id);
        Assert.Single(Directory.GetFiles(Path.Combine(folder, "damaged")));
        Assert.True(File.Exists(orphan));
        Assert.Equal(clip.Id, Assert.Single(store.Load()).Id);
        Assert.True(File.Exists(orphan));
        store.DeleteDamaged();
        Assert.False(File.Exists(orphan));
    }

    [Theory]
    [InlineData("contents")]
    [InlineData("clip")]
    [InlineData("cleanup")]
    public void InterruptedReplacementKeepsTheCommittedVersion(string step)
    {
        var store = new ClipStore(folder, protector, log);
        var clip = MakeClip(3);
        store.Save(clip);
        var original = Assert.Single(Directory.GetFiles(folder, "*.data"));
        clip.Contents = MakeClip(4).Contents;
        store.BeforeStep = stage =>
        {
            if (stage == step) throw new IOException();
        };
        var failures = 0;
        store.WriteFailed += () => failures++;
        store.Save(clip);
        store.Save(clip);
        Assert.Equal(1, failures);

        var reopened = new ClipStore(folder, protector, log);
        var saved = Assert.Single(reopened.Load());
        var data = Assert.Single(saved.Contents).Data();
        Assert.Equal(step == "cleanup" ? 4 : 3, data![0]);
        Assert.Equal(step != "cleanup", File.Exists(original));
        reopened.Delete([clip.Id]);
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public void WrongUserWith999ClipsLeavesEveryFileAlone()
    {
        var writer = new ClipStore(folder, protector, log);
        for (var i = 0; i < 999; i++)
            writer.Save(i < 50 ? MakeClip(3) : new() { Contents = [ClipContent.OfText("invented")] });
        var temp = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, "invented orphan");
        var before = Directory.GetFiles(folder).Order().ToArray();

        var wrongUser = new ClipStore(folder, new TestProtector(77), log);
        Assert.Empty(wrongUser.Load());
        Assert.True(wrongUser.Unavailable);
        wrongUser.Save(MakeClip(4));
        wrongUser.Delete([Guid.Parse(Path.GetFileNameWithoutExtension(before.First(p => p.EndsWith(".clip"))))]);
        Assert.Equal(before, Directory.GetFiles(folder).Order().ToArray());

        protector.Reads = 0;
        var clips = new ClipStore(folder, protector, log).Load();
        Assert.Equal(999, clips.Count);
        Assert.Equal(999, protector.Reads);
        Assert.Equal(3, clips.First(c => c.Content(ClipFormat.Image) is not null).Contents[0].Data()![0]);
        Assert.Equal(1000, protector.Reads);
    }

    [Fact]
    public void LazyDataChecksLengthAndHashAndMetadataWritesDoNotReadIt()
    {
        var store = new ClipStore(folder, protector, log);
        store.Save(MakeClip(3));
        var clip = Assert.Single(store.Load());
        protector.Reads = 0;
        clip.Title = "Invented picture";
        store.SaveMetadata(clip);
        Assert.Equal(0, protector.Reads);

        var path = Assert.Single(Directory.GetFiles(folder, "*.data"));
        File.WriteAllBytes(path, protector.Protect(new byte[65539]));
        Assert.Null(clip.Contents[0].Data());
        File.WriteAllBytes(path, protector.Protect([1]));
        Assert.Null(clip.Contents[0].Data());
        Assert.Equal("Invented picture", Assert.Single(store.Load()).Title);
    }

    private static Clip MakeClip(byte value) => new()
    {
        Title = "Invented picture",
        Contents = [new(ClipFormat.Image, Enumerable.Repeat(value, 65539).ToArray())]
    };

    public void Dispose() => Directory.Delete(folder, true);
}

internal sealed class TestLog : ILog
{
    public void Info(string message) { }
    public void Error(string message) { }
}

internal sealed class TestProtector(byte key = 13) : IProtector
{
    public int Reads { get; set; }

    public byte[] Protect(byte[] plain) => [key, .. plain.Select(value => (byte)(value ^ key))];

    public byte[] Unprotect(byte[] cipher)
    {
        Reads++;
        if (cipher.Length == 0 || cipher[0] != key) throw new CryptographicException();
        return cipher.AsSpan(1).ToArray().Select(value => (byte)(value ^ key)).ToArray();
    }
}

public class ClearAllTests
{
    [Fact]
    public void ClearAllAlsoDeletesDamagedFiles()
    {
        var folder = Directory.CreateTempSubdirectory("maccyplus-damaged").FullName;
        try
        {
            var clips = Path.Combine(folder, "history");
            var store = new ClipStore(clips, new TestProtector(), new TestLog());
            var history = new History(store, new SettingsStore(folder, new TestLog()), TimeProvider.System, new TestLog());
            for (var i = 0; i < 5; i++) history.Add([ClipContent.OfText($"value {i}")]);
            File.WriteAllText(Directory.GetFiles(clips, "*.clip")[0], "broken");
            history = new(store, new SettingsStore(folder, new TestLog()), TimeProvider.System, new TestLog());
            Assert.Single(Directory.GetFiles(Path.Combine(clips, "damaged")));

            history.ClearAll();

            Assert.Empty(Directory.GetFiles(clips, "*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
