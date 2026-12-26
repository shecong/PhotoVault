namespace PhotoVault;

record ScanFolder(string Id, string Path);
[Flags]
enum MediaKind { None = 0, Photo = 1, Video = 2 }
record FolderListing(List<ScanFolder> Folders, MediaKind Media);
record CloudItem(string Id, string Name, bool Folder, long Size, long Modified, string? Thumbnail,
    string? Parent = null, string? RemoteId = null);
