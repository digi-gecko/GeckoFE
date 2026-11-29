using WinPEExplorer.Core;
using WinPEExplorer.FileSystem;
using WinPEExplorer.Hashing;

namespace WinPEExplorer.Tests;

/// <summary>A fake volume layer: paths under <see cref="ReadOnlyRoot"/> behave as a read-only evidence volume.</summary>
internal sealed class FakeVolumes(string readOnlyRoot) : IVolumeAccess
{
    public string ReadOnlyRoot { get; } = readOnlyRoot;

    public bool IsReadOnly(string path) => Path.GetFullPath(path).StartsWith(ReadOnlyRoot, StringComparison.OrdinalIgnoreCase);

    public string VolumeId(string path) => IsReadOnly(path) ? "evidence" : "destination";
}

internal static class Program
{
    private static int passed;

    private static async Task<int> Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "WinPEExplorer-tests-" + Guid.NewGuid().ToString("N"));
        var evidence = Directory.CreateDirectory(Path.Combine(root, "evidence")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
        var policy = new ForensicAccessPolicy(new FakeVolumes(evidence), "X:");
        using var engine = new FileOperationEngine(policy);
        try
        {
            File.WriteAllText(Path.Combine(evidence, "report.txt"), "evidence");
            Test("Programs run only from the system drive", () =>
            {
                Check(policy.Open(@"X:\Tools\tool.exe", out _) == OpenAction.Run, "X: program");
                Check(policy.Open(Path.Combine(output, "setup.exe"), out _) == OpenAction.Blocked, "Program on a writable non-system volume");
                Check(policy.Open(Path.Combine(evidence, "script.ps1"), out var reason) == OpenAction.Blocked && reason.Length > 0, "Script on evidence");
                Check(policy.Open(Path.Combine(evidence, "notes.txt"), out _) == OpenAction.Notepad, "Text opens in Notepad anywhere");
                Check(policy.Open(Path.Combine(evidence, "photo.jpg"), out _) == OpenAction.Blocked, "Associated open blocked on evidence");
                Check(policy.Open(Path.Combine(output, "photo.jpg"), out _) == OpenAction.Associated, "Associated open allowed on a writable volume");
            });
            await TestAsync("Creating on evidence is blocked; on a writable volume it works", async () =>
            {
                var blocked = await engine.ExecuteAsync(FileOperationRequest.CreateDirectory(Path.Combine(evidence, "new")));
                Check(blocked.ErrorCode == FileOperationErrorCode.PolicyDenied && !Directory.Exists(Path.Combine(evidence, "new")), "Evidence create");
                var created = await engine.ExecuteAsync(FileOperationRequest.CreateFile(Path.Combine(output, "notes.txt")));
                Check(created.IsSuccess && File.Exists(Path.Combine(output, "notes.txt")), "Destination create");
            });
            await TestAsync("Copying out of evidence is allowed and leaves no partial file", async () =>
            {
                var copy = await engine.ExecuteAsync(FileOperationRequest.Copy(Path.Combine(evidence, "report.txt"), Path.Combine(output, "report.txt"), verify: true));
                Check(copy.IsSuccess && File.ReadAllText(Path.Combine(output, "report.txt")) == "evidence", "Copy result");
                Check(Directory.GetFiles(output, "*.partial").Length == 0, "Partial file left behind");
            });
            await TestAsync("Moving or deleting from evidence is blocked before any change", async () =>
            {
                var move = await engine.ExecuteAsync(FileOperationRequest.Move(Path.Combine(evidence, "report.txt"), Path.Combine(output, "moved.txt")));
                Check(move.ErrorCode == FileOperationErrorCode.PolicyDenied && File.Exists(Path.Combine(evidence, "report.txt")) && !File.Exists(Path.Combine(output, "moved.txt")), "Move");
                var delete = await engine.ExecuteAsync(FileOperationRequest.Delete(Path.Combine(evidence, "report.txt")));
                Check(delete.ErrorCode == FileOperationErrorCode.PolicyDenied && File.Exists(Path.Combine(evidence, "report.txt")), "Delete");
            });
            await TestAsync("Case-only renames work for files and folders", async () =>
            {
                var file = await engine.ExecuteAsync(FileOperationRequest.Rename(Path.Combine(output, "notes.txt"), Path.Combine(output, "Notes.txt")));
                Check(file.IsSuccess && Directory.GetFiles(output, "Notes.txt").Single().EndsWith("Notes.txt", StringComparison.Ordinal), "File case rename");
                Directory.CreateDirectory(Path.Combine(output, "case"));
                var folder = await engine.ExecuteAsync(FileOperationRequest.Rename(Path.Combine(output, "case"), Path.Combine(output, "CASE")));
                Check(folder.IsSuccess && Directory.GetDirectories(output, "CASE").Single().EndsWith("CASE", StringComparison.Ordinal), "Folder case rename");
            });
            await TestAsync("Long names still copy (short partial names)", async () =>
            {
                var name = new string('n', 230) + ".bin";
                var source = Path.Combine(output, name);
                File.WriteAllBytes(source, new byte[16]);
                Directory.CreateDirectory(Path.Combine(output, "copies"));
                var copy = await engine.ExecuteAsync(FileOperationRequest.Copy(source, Path.Combine(output, "copies", name)));
                Check(copy.IsSuccess, copy.Message);
            });
            Test("The Windows volume query sees the temp drive as writable", () =>
                Check(!new WindowsVolumeAccess().IsReadOnly(Path.GetTempPath()) && new WindowsVolumeAccess().VolumeId(root).StartsWith(@"\\?\Volume", StringComparison.Ordinal), "Volume query"));
            Test("BitLocker boot sectors are recognised", () =>
            {
                var sector = new byte[512];
                System.Text.Encoding.ASCII.GetBytes("NTFS    ").CopyTo(sector, 3);
                Check(!BitLockerVolume.IsBitLockerSector(sector), "NTFS sector");
                System.Text.Encoding.ASCII.GetBytes("-FVE-FS-").CopyTo(sector, 3);
                Check(BitLockerVolume.IsBitLockerSector(sector), "BitLocker sector");
                var toGo = new byte[512];
                System.Text.Encoding.ASCII.GetBytes("MSWIN4.1").CopyTo(toGo, 3);
                new Guid("4967d63b-2e29-4ad8-8399-f6a339e3d001").ToByteArray().CopyTo(toGo, 424);
                Check(BitLockerVolume.IsBitLockerSector(toGo), "BitLocker To Go sector");
                Check(!BitLockerVolume.IsBitLockerSector(new byte[100]), "Short read");
            });
            await TestAsync("Hashing works and manifests refuse files outside the base folder", async () =>
            {
                var results = await new FileHashService().ComputeAsync([Path.Combine(evidence, "report.txt")], [HashAlgorithmKind.Sha256]);
                Check(results.Count == 1 && results[0].GetHash(HashAlgorithmKind.Sha256).Length == 64, "Hash");
                var outside = false;
                try
                {
                    HashManifestSerializer.Create(results, output);
                }
                catch (ArgumentException)
                {
                    outside = true;
                }

                Check(outside, "A file outside the base folder must be refused");
                Check(HashManifestSerializer.Create(results, evidence).Entries[0].Path == "report.txt", "Relative manifest path");
                // A manifest saved at the top of a drive (C:\) must still find the files beside it.
                Check(HashManifestVerifier.IsWithin(@"C:\", @"C:\report.txt") && HashManifestVerifier.IsWithin(@"C:\", @"C:\Case\report.txt"), "Files in a drive-root manifest's folder");
                Check(HashManifestVerifier.IsWithin(@"C:\Case", @"C:\Case\report.txt") && !HashManifestVerifier.IsWithin(@"C:\Case", @"C:\Case2\report.txt") && !HashManifestVerifier.IsWithin(@"C:\", @"D:\report.txt"), "Files outside the manifest folder");
                var verified = await new HashManifestVerifier(new FileHashService()).VerifyAsync(HashManifestSerializer.Create(results, evidence), evidence);
                Check(verified.Count == 1 && verified[0].Status == ManifestVerificationStatus.Matched, "A manifest verifies the file it was made from: " + verified[0].Status);
            });
            Console.WriteLine($"{passed} checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("FAIL " + exception);
            return 1;
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void Test(string name, Action body)
    {
        body();
        passed++;
        Console.WriteLine("PASS " + name);
    }

    private static async Task TestAsync(string name, Func<Task> body)
    {
        await body();
        passed++;
        Console.WriteLine("PASS " + name);
    }
}
