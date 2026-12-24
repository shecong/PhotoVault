namespace PhotoVault;

record ScanRange(ScanFolder Folder, bool Recursive)
{
    public bool Contains(Photo p) => p.Path.StartsWith(Folder.Path, StringComparison.Ordinal) &&
        (Recursive || !p.Path.AsSpan(Folder.Path.Length).Contains('/'));
}
