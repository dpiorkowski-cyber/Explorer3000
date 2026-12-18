namespace Explorer3000.Android.Services.Backup;

/// <summary>Szkielet - do zrobienia.</summary>
sealed class AppsPart : IBackupPart
{
    public string Id => "apps";
    public string Title => L.T("Aplikacje");
    public string Description => "";
    public string[] ExportPermissions => Array.Empty<string>();
    public string[] RestorePermissions => Array.Empty<string>();
    public string[] Files => Array.Empty<string>();
    public string Export(BackupExportContext ctx) => throw new NotSupportedException();
    public Task<string?> RestoreAsync(BackupRestoreContext ctx) => Task.FromResult<string?>(null);
}