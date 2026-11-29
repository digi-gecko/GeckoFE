using System.Security.Cryptography;
using WinPEExplorer.Core;

namespace WinPEExplorer.FileSystem;

/// <summary>
/// Serializes filesystem mutations, checks the central access policy at the OS boundary,
/// and reports partial completion instead of hiding it.
/// </summary>
public sealed class FileOperationEngine(ForensicAccessPolicy accessPolicy) : IDisposable
{
    private const int CopyBufferSize = 1024 * 1024;
    private readonly SemaphoreSlim _queue = new(1, 1);

    public void Dispose() => _queue.Dispose();

    public async Task<FileOperationResult> ExecuteAsync(
        FileOperationRequest request,
        IProgress<FileOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            await _queue.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Result(request, FileOperationOutcome.Cancelled, FileOperationErrorCode.Cancelled, "Operation cancelled before it started.");
        }

        var completed = new List<string>();
        var residual = new List<string>();

        try
        {
            ValidateRequest(request);
            await ExecuteCoreAsync(request, completed, residual, progress, cancellationToken).ConfigureAwait(false);
            return Result(request, FileOperationOutcome.Completed, FileOperationErrorCode.None, "Operation completed.", completed, residual);
        }
        catch (OperationCanceledException)
        {
            return Result(
                request,
                completed.Count == 0 ? FileOperationOutcome.Cancelled : FileOperationOutcome.PartiallyCompleted,
                FileOperationErrorCode.Cancelled,
                "Operation cancelled. Review any completed and residual paths.",
                completed,
                residual);
        }
        catch (WriteOperationBlockedException exception)
        {
            return Result(request, FileOperationOutcome.Failed, FileOperationErrorCode.PolicyDenied, exception.Message, completed, residual);
        }
        catch (FileOperationConflictException exception)
        {
            if (request.ConflictResolution == FileConflictResolution.Skip)
            {
                return Result(request, FileOperationOutcome.Skipped, FileOperationErrorCode.Conflict, exception.Message, completed, residual);
            }

            return Result(request, FileOperationOutcome.Failed, FileOperationErrorCode.Conflict, exception.Message, completed, residual);
        }
        catch (NotSupportedException exception)
        {
            return Result(request, FileOperationOutcome.Failed, FileOperationErrorCode.Unsupported, exception.Message, completed, residual);
        }
        catch (FileNotFoundException exception)
        {
            return Result(request, FileOperationOutcome.Failed, FileOperationErrorCode.NotFound, exception.Message, completed, residual);
        }
        catch (DirectoryNotFoundException exception)
        {
            return Result(request, FileOperationOutcome.Failed, FileOperationErrorCode.NotFound, exception.Message, completed, residual);
        }
        catch (UnauthorizedAccessException exception)
        {
            return Result(request, FileOperationOutcome.Failed, FileOperationErrorCode.AccessDenied, exception.Message, completed, residual);
        }
        catch (IOException exception)
        {
            return Result(
                request,
                completed.Count == 0 ? FileOperationOutcome.Failed : FileOperationOutcome.PartiallyCompleted,
                FileOperationErrorCode.IoError,
                exception.Message,
                completed,
                residual);
        }
        catch (ArgumentException exception)
        {
            return Result(request, FileOperationOutcome.Failed, FileOperationErrorCode.InvalidRequest, exception.Message, completed, residual);
        }
        catch (Exception exception)
        {
            return Result(
                request,
                completed.Count == 0 ? FileOperationOutcome.Failed : FileOperationOutcome.PartiallyCompleted,
                FileOperationErrorCode.Unknown,
                exception.Message,
                completed,
                residual);
        }
        finally
        {
            _queue.Release();
        }
    }

    private async Task ExecuteCoreAsync(
        FileOperationRequest request,
        List<string> completed,
        List<string> residual,
        IProgress<FileOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        switch (request.Kind)
        {
            case FileOperationKind.CreateFile:
                cancellationToken.ThrowIfCancellationRequested();
                var filePath = GetRequiredPath(request.DestinationPath, nameof(request.DestinationPath));
                accessPolicy.DemandWrite(OperationIntent.Create, filePath);
                CreateEmptyFile(filePath);
                completed.Add(filePath);
                break;

            case FileOperationKind.CreateDirectory:
                var directoryPath = GetRequiredPath(request.DestinationPath, nameof(request.DestinationPath));
                accessPolicy.DemandWrite(OperationIntent.Create, directoryPath);
                if (File.Exists(directoryPath) || Directory.Exists(directoryPath))
                {
                    throw new FileOperationConflictException($"The destination '{directoryPath}' already exists.");
                }

                Directory.CreateDirectory(directoryPath);
                completed.Add(directoryPath);
                break;

            case FileOperationKind.Copy:
                // Copying out of evidence is allowed; only the destination must be writable.
                accessPolicy.DemandWrite(OperationIntent.Copy, GetRequiredPath(request.DestinationPath, nameof(request.DestinationPath)));
                await CopyAsync(request, completed, residual, progress, cancellationToken).ConfigureAwait(false);
                break;

            case FileOperationKind.Move:
                // A move deletes its source, so both ends must be writable before any byte is copied.
                accessPolicy.DemandWrite(OperationIntent.Move, GetRequiredPath(request.DestinationPath, nameof(request.DestinationPath)));
                accessPolicy.DemandWrite(OperationIntent.Delete, GetRequiredPath(request.SourcePath, nameof(request.SourcePath)));
                await MoveAsync(request, completed, residual, progress, cancellationToken).ConfigureAwait(false);
                break;

            case FileOperationKind.Rename:
                accessPolicy.DemandWrite(OperationIntent.Rename, GetRequiredPath(request.SourcePath, nameof(request.SourcePath)));
                Rename(request, completed);
                break;

            case FileOperationKind.Delete:
                accessPolicy.DemandWrite(OperationIntent.Delete, GetRequiredPath(request.SourcePath, nameof(request.SourcePath)));
                Delete(request, completed);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(request), request.Kind, "Unknown operation kind.");
        }
    }

    private static void CreateEmptyFile(string path)
    {
        FileStream stream;
        try
        {
            // CreateNew is atomic: even a competing creation cannot overwrite data.
            stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (IOException) when (File.Exists(path) || Directory.Exists(path))
        {
            throw new FileOperationConflictException($"The destination '{path}' already exists.");
        }
        catch (UnauthorizedAccessException) when (Directory.Exists(path))
        {
            throw new FileOperationConflictException($"The destination '{path}' already exists.");
        }

        stream.Dispose();
    }

    private static async Task CopyAsync(
        FileOperationRequest request,
        List<string> completed,
        List<string> residual,
        IProgress<FileOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var source = GetRequiredPath(request.SourcePath, nameof(request.SourcePath));
        var destination = GetRequiredPath(request.DestinationPath, nameof(request.DestinationPath));

        if (File.Exists(source))
        {
            await CopyFileAsync(request, source, destination, completed, residual, progress, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!Directory.Exists(source))
        {
            throw new FileNotFoundException("The source path does not exist.", source);
        }

        await CopyDirectoryAsync(request, source, destination, completed, residual, progress, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CopyFileAsync(
        FileOperationRequest request,
        string source,
        string destination,
        List<string> completed,
        List<string> residual,
        IProgress<FileOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        CheckFileConflict(destination, request.ConflictResolution);
        if ((File.Exists(destination) || Directory.Exists(destination)) && request.ConflictResolution == FileConflictResolution.Skip)
        {
            throw new FileOperationConflictException($"Skipped because '{destination}' already exists.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        // A short, hidden-style name beside the target, so long source names cannot overflow the 255-character limit.
        var temporaryPath = Path.Combine(Path.GetDirectoryName(destination)!, $".{request.OperationId:N}-{completed.Count}.partial");
        residual.Add(temporaryPath);

        try
        {
            var sourceInfo = new FileInfo(source);
            sourceInfo.Refresh();
            var creationTime = sourceInfo.CreationTimeUtc;
            var writeTime = sourceInfo.LastWriteTimeUtc;
            var accessTime = sourceInfo.LastAccessTimeUtc;
            var length = sourceInfo.Length;
            var completedBytes = 0L;
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[CopyBufferSize];
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    completedBytes += read;
                    progress?.Report(new FileOperationProgress(request.OperationId, request.Kind, source, completedBytes, length, completed.Count));
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            if (request.VerifyCopy && !await FilesMatchAsync(source, temporaryPath, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException($"Verification failed for '{source}'.");
            }

            File.SetCreationTimeUtc(temporaryPath, creationTime);
            File.SetLastWriteTimeUtc(temporaryPath, writeTime);
            File.SetLastAccessTimeUtc(temporaryPath, accessTime);
            File.Move(temporaryPath, destination, request.ConflictResolution == FileConflictResolution.Replace);
            residual.Remove(temporaryPath);
            completed.Add(destination);
        }
        catch
        {
            TryDeleteTemporary(temporaryPath, residual);
            throw;
        }
    }

    private static async Task CopyDirectoryAsync(
        FileOperationRequest request,
        string source,
        string destination,
        List<string> completed,
        List<string> residual,
        IProgress<FileOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        EnsureDestinationIsNotInsideSource(source, destination);

        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new NotSupportedException("Copying a directory reparse point is not supported in Phase 2.");
        }

        if (File.Exists(destination) || Directory.Exists(destination))
        {
            if (request.ConflictResolution == FileConflictResolution.Skip)
            {
                throw new FileOperationConflictException($"Skipped because '{destination}' already exists.");
            }

            if (request.ConflictResolution == FileConflictResolution.Replace)
            {
                throw new NotSupportedException("Replacing an existing directory is intentionally not supported because it cannot be made atomic.");
            }

            throw new FileOperationConflictException($"The destination '{destination}' already exists.");
        }

        Directory.CreateDirectory(destination);
        residual.Add(destination);

        var directoryTimes = new Stack<(string Destination, DateTime Creation, DateTime Write, DateTime Access)>();
        var pendingDirectories = new Stack<(string Source, string Destination)>();
        pendingDirectories.Push((source, destination));
        while (pendingDirectories.Count > 0)
        {
            var current = pendingDirectories.Pop();
            var sourceInfo = new DirectoryInfo(current.Source);
            sourceInfo.Refresh();
            directoryTimes.Push((current.Destination, sourceInfo.CreationTimeUtc, sourceInfo.LastWriteTimeUtc, sourceInfo.LastAccessTimeUtc));
            foreach (var file in Directory.EnumerateFiles(current.Source, "*", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = Path.Combine(current.Destination, Path.GetFileName(file));
                var childRequest = request with
                {
                    SourcePath = file,
                    DestinationPath = target,
                    ConflictResolution = FileConflictResolution.Fail
                };
                await CopyFileAsync(childRequest, file, target, completed, residual, progress, cancellationToken).ConfigureAwait(false);
            }

            foreach (var directory in Directory.EnumerateDirectories(current.Source, "*", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new NotSupportedException($"Directory reparse point '{directory}' was not followed.");
                }

                var target = Path.Combine(current.Destination, Path.GetFileName(directory));
                Directory.CreateDirectory(target);
                pendingDirectories.Push((directory, target));
            }
        }

        foreach (var times in directoryTimes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.SetCreationTimeUtc(times.Destination, times.Creation);
            Directory.SetLastWriteTimeUtc(times.Destination, times.Write);
            Directory.SetLastAccessTimeUtc(times.Destination, times.Access);
        }

        residual.Remove(destination);
        completed.Add(destination);
    }

    private async Task MoveAsync(
        FileOperationRequest request,
        List<string> completed,
        List<string> residual,
        IProgress<FileOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var source = GetRequiredPath(request.SourcePath, nameof(request.SourcePath));
        var destination = GetRequiredPath(request.DestinationPath, nameof(request.DestinationPath));
        GuardNotRoot(source);

        if (SameVolume(source, destination))
        {
            if (File.Exists(source))
            {
                CheckFileConflict(destination, request.ConflictResolution);
                if ((File.Exists(destination) || Directory.Exists(destination)) && request.ConflictResolution == FileConflictResolution.Skip)
                {
                    throw new FileOperationConflictException($"Skipped because '{destination}' already exists.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Move(source, destination, request.ConflictResolution == FileConflictResolution.Replace);
            }
            else if (Directory.Exists(source))
            {
                EnsureDestinationIsNotInsideSource(source, destination);
                if (File.Exists(destination) || Directory.Exists(destination))
                {
                    if (request.ConflictResolution == FileConflictResolution.Replace)
                    {
                        throw new NotSupportedException("Replacing an existing directory is intentionally not supported because it cannot be made atomic.");
                    }

                    throw new FileOperationConflictException($"The destination '{destination}' already exists.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                Directory.Move(source, destination);
            }
            else
            {
                throw new FileNotFoundException("The source path does not exist.", source);
            }

            completed.Add(destination);
            return;
        }

        await CopyAsync(request with { Kind = FileOperationKind.Copy }, completed, residual, progress, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (File.Exists(source))
        {
            File.Delete(source);
        }
        else
        {
            Directory.Delete(source, recursive: true);
        }
    }

    private static void Rename(FileOperationRequest request, List<string> completed)
    {
        var source = GetRequiredPath(request.SourcePath, nameof(request.SourcePath));
        var destination = GetRequiredPath(request.DestinationPath, nameof(request.DestinationPath));
        GuardNotRoot(source);

        if (!string.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(destination), StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Rename must keep the item in its current directory. Use move for a different destination.");
        }

        // A case-only rename ("report.txt" to "Report.txt") names the same item, not a conflict.
        var caseOnly = string.Equals(source, destination, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(destination) || Directory.Exists(destination)))
        {
            throw new FileOperationConflictException($"The destination '{destination}' already exists.");
        }

        if (File.Exists(source))
        {
            File.Move(source, destination);
        }
        else if (Directory.Exists(source))
        {
            if (caseOnly)
            {
                // Directory.Move rejects names that differ only in case; go through a temporary name.
                var temporary = Path.Combine(Path.GetDirectoryName(source)!, $".{request.OperationId:N}.rename");
                Directory.Move(source, temporary);
                Directory.Move(temporary, destination);
            }
            else
            {
                Directory.Move(source, destination);
            }
        }
        else
        {
            throw new FileNotFoundException("The source path does not exist.", source);
        }

        completed.Add(destination);
    }

    private static void Delete(FileOperationRequest request, List<string> completed)
    {
        var path = GetRequiredPath(request.SourcePath, nameof(request.SourcePath));
        GuardNotRoot(path);

        if (File.Exists(path))
        {
            File.Delete(path);
        }
        else if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
        else
        {
            throw new FileNotFoundException("The path does not exist.", path);
        }

        completed.Add(path);
    }

    private static void ValidateRequest(FileOperationRequest request)
    {
        if (request.Kind is not (FileOperationKind.Copy or FileOperationKind.Move or FileOperationKind.Rename))
        {
            return;
        }

        var source = GetRequiredPath(request.SourcePath, nameof(request.SourcePath));
        var destination = GetRequiredPath(request.DestinationPath, nameof(request.DestinationPath));
        // Renames may change only letter case; copies and moves need a genuinely different target.
        var comparison = request.Kind == FileOperationKind.Rename ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (string.Equals(source, destination, comparison))
        {
            throw new ArgumentException("Source and destination must be different.");
        }
    }

    private static void CheckFileConflict(string destination, FileConflictResolution resolution)
    {
        if (!File.Exists(destination) && !Directory.Exists(destination))
        {
            return;
        }

        if (resolution == FileConflictResolution.Replace && Directory.Exists(destination))
        {
            throw new NotSupportedException("A file operation cannot replace an existing directory.");
        }

        if (resolution == FileConflictResolution.Fail)
        {
            throw new FileOperationConflictException($"The destination '{destination}' already exists.");
        }
    }

    private static async Task<bool> FilesMatchAsync(string leftPath, string rightPath, CancellationToken cancellationToken)
    {
        await using var left = new FileStream(leftPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var right = new FileStream(rightPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var leftHash = await SHA256.HashDataAsync(left, cancellationToken).ConfigureAwait(false);
        var rightHash = await SHA256.HashDataAsync(right, cancellationToken).ConfigureAwait(false);
        return CryptographicOperations.FixedTimeEquals(leftHash, rightHash);
    }

    private static string GetRequiredPath(string? path, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameterName);
        return Path.GetFullPath(path);
    }

    private static void GuardNotRoot(string path)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(fullPath) ?? string.Empty);
        if (fullPath.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A volume root cannot be renamed, moved, or deleted.", nameof(path));
        }
    }

    private static void EnsureDestinationIsNotInsideSource(string source, string destination)
    {
        var sourcePrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)) + Path.DirectorySeparatorChar;
        var fullDestination = Path.GetFullPath(destination);
        if (fullDestination.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A directory cannot be copied or moved inside itself.");
        }
    }

    /// <summary>Compares volume identities, so folder mounts and junctions are not mistaken for one volume.</summary>
    private bool SameVolume(string left, string right)
    {
        var destinationParent = Path.GetDirectoryName(right) ?? right;
        return string.Equals(
            accessPolicy.Volumes.VolumeId(left),
            accessPolicy.Volumes.VolumeId(Directory.Exists(destinationParent) ? destinationParent : right),
            StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDeleteTemporary(string path, List<string> residual)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            residual.Remove(path);
        }
        catch (IOException)
        {
            // The residual path remains in the result for operator review.
        }
        catch (UnauthorizedAccessException)
        {
            // The residual path remains in the result for operator review.
        }
    }

    private static FileOperationResult Result(
        FileOperationRequest request,
        FileOperationOutcome outcome,
        FileOperationErrorCode errorCode,
        string message,
        IReadOnlyList<string>? completed = null,
        IReadOnlyList<string>? residual = null) =>
        new(request.OperationId, outcome, errorCode, message, completed ?? [], residual ?? []);

    private sealed class FileOperationConflictException(string message) : IOException(message);
}
