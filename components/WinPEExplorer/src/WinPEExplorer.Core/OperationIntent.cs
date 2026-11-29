namespace WinPEExplorer.Core;

/// <summary>Classifies a write before it reaches an operating-system boundary.</summary>
public enum OperationIntent
{
    Create,
    Copy,
    Move,
    Rename,
    Delete,
    Export
}
