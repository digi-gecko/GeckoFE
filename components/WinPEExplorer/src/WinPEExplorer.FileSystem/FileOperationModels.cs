namespace WinPEExplorer.FileSystem;

public enum FileOperationKind
{
    CreateDirectory,
    Copy,
    Move,
    Rename,
    Delete,
    CreateFile
}

public enum FileConflictResolution
{
    Fail,
    Skip,
    Replace
}

public enum FileOperationOutcome
{
    Completed,
    Skipped,
    Cancelled,
    Failed,
    PartiallyCompleted
}

public enum FileOperationErrorCode
{
    None,
    InvalidRequest,
    NotFound,
    Conflict,
    AccessDenied,
    PolicyDenied,
    Cancelled,
    Unsupported,
    IoError,
    Unknown
}

public sealed record FileOperationRequest(
    FileOperationKind Kind,
    string? SourcePath,
    string? DestinationPath,
    FileConflictResolution ConflictResolution = FileConflictResolution.Fail,
    bool VerifyCopy = false)
{
    public Guid OperationId { get; init; } = Guid.NewGuid();

    public static FileOperationRequest CreateDirectory(string path) =>
        new(FileOperationKind.CreateDirectory, null, path);

    public static FileOperationRequest CreateFile(string path) =>
        new(FileOperationKind.CreateFile, null, path);

    public static FileOperationRequest Copy(
        string sourcePath,
        string destinationPath,
        FileConflictResolution resolution = FileConflictResolution.Fail,
        bool verify = false) =>
        new(FileOperationKind.Copy, sourcePath, destinationPath, resolution, verify);

    public static FileOperationRequest Move(
        string sourcePath,
        string destinationPath,
        FileConflictResolution resolution = FileConflictResolution.Fail,
        bool verify = false) =>
        new(FileOperationKind.Move, sourcePath, destinationPath, resolution, verify);

    public static FileOperationRequest Rename(string sourcePath, string destinationPath) =>
        new(FileOperationKind.Rename, sourcePath, destinationPath);

    public static FileOperationRequest Delete(string path) =>
        new(FileOperationKind.Delete, path, null);
}

public sealed record FileOperationProgress(
    Guid OperationId,
    FileOperationKind Kind,
    string CurrentPath,
    long CompletedBytes,
    long? TotalBytes,
    int CompletedItems);

public sealed record FileOperationResult(
    Guid OperationId,
    FileOperationOutcome Outcome,
    FileOperationErrorCode ErrorCode,
    string Message,
    IReadOnlyList<string> CompletedPaths,
    IReadOnlyList<string> ResidualPaths)
{
    public bool IsSuccess => Outcome is FileOperationOutcome.Completed or FileOperationOutcome.Skipped;
}
