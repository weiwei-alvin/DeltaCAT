namespace DeltaCAT.Desktop.ViewModels;

public sealed class RolePreflightItemViewModel : ViewModelBase
{
    private string _roleName = string.Empty;
    private string _roleLabel = string.Empty;
    private bool _isOptional;
    private bool _isPresent;
    private string _filePath = string.Empty;
    private string _fileName = "(Not Selected)";
    private long _byteSize;
    private string _sha256 = string.Empty;
    private string _statusBadge = "Missing";
    private bool _hasRevisions;
    private bool _hasBlockingRevisions;
    private string _revisionSummary = "Not inspected";
    private string _unsupportedBoundariesSummary = "None";
    private string _errorDetail = string.Empty;

    public string RoleName { get => _roleName; set => SetProperty(ref _roleName, value); }
    public string RoleLabel { get => _roleLabel; set => SetProperty(ref _roleLabel, value); }
    public bool IsOptional { get => _isOptional; set => SetProperty(ref _isOptional, value); }
    public bool IsPresent { get => _isPresent; set => SetProperty(ref _isPresent, value); }
    public string FilePath { get => _filePath; set => SetProperty(ref _filePath, value); }
    public string FileName { get => _fileName; set => SetProperty(ref _fileName, value); }
    public long ByteSize { get => _byteSize; set => SetProperty(ref _byteSize, value); }
    public string Sha256 { get => _sha256; set => SetProperty(ref _sha256, value); }
    public string StatusBadge { get => _statusBadge; set => SetProperty(ref _statusBadge, value); }
    public bool HasRevisions { get => _hasRevisions; set => SetProperty(ref _hasRevisions, value); }
    public bool HasBlockingRevisions { get => _hasBlockingRevisions; set => SetProperty(ref _hasBlockingRevisions, value); }
    public string RevisionSummary { get => _revisionSummary; set => SetProperty(ref _revisionSummary, value); }
    public string UnsupportedBoundariesSummary { get => _unsupportedBoundariesSummary; set => SetProperty(ref _unsupportedBoundariesSummary, value); }
    public string ErrorDetail { get => _errorDetail; set => SetProperty(ref _errorDetail, value); }

    public string ShortHash => Sha256.Length >= 16 ? $"{Sha256[..16]}..." : (string.IsNullOrEmpty(Sha256) ? "—" : Sha256);
    public string FormattedSize => ByteSize > 0 ? $"{ByteSize:N0} B" : "—";
}
