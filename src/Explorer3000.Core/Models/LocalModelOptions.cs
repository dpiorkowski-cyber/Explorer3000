using System.Text.Json.Serialization;

namespace Explorer3000.Models;

/// <summary>Lokalny model językowy (Lemonade, Ollama, LM Studio, llama.cpp), z którego program może brać podpowiedzi.</summary>
public sealed class LocalModelOptions
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    /// <summary>Domyślnie wyłączone: bez zgody użytkownika program nie pyta żadnego modelu.</summary>
    public bool Enabled { get; set; }
    /// <summary>Np. „http://localhost:13305/v1”.</summary>
    public string Server { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>Modele, których użytkownik nie chce tu widzieć do wyboru.</summary>
    public List<string> Ignored { get; set; } = new();
}
