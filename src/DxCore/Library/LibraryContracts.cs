namespace DxCore.Library;

public sealed record LibraryInfo(string LibraryDir, int DocumentCount, int AssetCount);
public sealed record LibraryIdRequest(string Id);
public sealed record LibrarySearchRequest(string? Query = null, string? Kind = null);
public sealed record LibrarySaveDocumentRequest(string? Id, string Title, string Body, string? Platform = null);
public sealed record LibraryPathRequest(string Path);
public sealed record LibraryAddImageRequest(string Path, string? Title = null, string? Note = null);
public sealed record LibrarySaveAssetRequest(string Id, string Title, string Note);
public sealed record LibraryOperationResult(bool Ok, string Message, int Documents = 0, int Assets = 0, int Conflicts = 0, long Bytes = 0);
public sealed record LibraryList(IReadOnlyList<LibraryItem> Items);
public sealed record LibraryItem(string Id, string Kind, string Title, string Body, string Platform, string FileHash, string SourceServer, string CloudId, long CloudRevision, long LocalRevision, bool Dirty, string UpdatedAt, string OriginalName = "", string Mime = "", string ConflictOf = "");
public sealed record LibraryFile(string Sha256, string Path, long Size, string Mime, string Name, string SourceServer = "", string RemoteId = "");
public sealed record LocalDocumentView(LibraryItem Item, string FilePath, IReadOnlyList<LibraryFile> Files);
