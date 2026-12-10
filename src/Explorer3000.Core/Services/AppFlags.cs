namespace Explorer3000.Services;

/// <summary>Flagi linii poleceń wspólne dla Windows i Linuksa.</summary>
public static class AppFlags
{
    /// <summary>Start z systemem: bez okna, tylko ikona w zasobniku. Gdy program już działa, kończy się bez komunikatu.</summary>
    public const string Background = "--w-tle";
}
