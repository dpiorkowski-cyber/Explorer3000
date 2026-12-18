namespace Explorer3000.Android.Services.Backup;

/// <summary>Szkielet - do zrobienia.</summary>
sealed class SmsPart : IBackupPart
{
    public string Id => "sms";
    public string Title => L.T("SMS");
    public string Description => "";
    public string[] ExportPermissions => Array.Empty<string>();
    public string[] RestorePermissions => Array.Empty<string>();
    public string[] Files => Array.Empty<string>();
    public string Export(BackupExportContext ctx) => throw new NotSupportedException();
    public Task<string?> RestoreAsync(BackupRestoreContext ctx) => Task.FromResult<string?>(null);
}