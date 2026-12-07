using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

namespace CasinoWeb.Data;

/// <summary>A saved game that cannot be read: other keys, a corrupt row or a format this code does not know.</summary>
public sealed class SavedGameException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Turns a game's state into the bytes <see cref="IWebCasinoStore"/> keeps and back: JSON in an envelope that carries a format
/// version, protected with the casino's Data Protection keys, so the database (Adminer, a backup) shows no card of a game
/// being played.
/// </summary>
public sealed class GameSaves(IWebCasinoStore store, IDataProtectionProvider protection)
{
    /// <summary>Raised when the saved shape changes in a way an older save cannot be read as.</summary>
    public const int FormatVersion = 1;

    public const string Purpose = "casino-games";

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly IDataProtector _protector = protection.CreateProtector(Purpose);

    /// <summary>Saves the state of one game, replacing the one before it. Throws when the store does.</summary>
    public Task SaveAsync<T>(string game, T state, DateTimeOffset updatedAt)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new Envelope<T>(FormatVersion, state), Json);
        return store.SaveGameAsync(game, _protector.Protect(json), updatedAt);
    }

    public Task DeleteAsync(string game) => store.DeleteGameAsync(game);

    /// <summary>Reads what <see cref="SaveAsync{T}"/> wrote; throws <see cref="SavedGameException"/> when it cannot.</summary>
    public T Read<T>(byte[] saved)
    {
        try
        {
            using var document = JsonDocument.Parse(_protector.Unprotect(saved));
            var version = document.RootElement.GetProperty("Version").GetInt32();
            if (version != FormatVersion)
            {
                throw new SavedGameException($"Saved game format {version}, this casino reads format {FormatVersion}");
            }

            return document.RootElement.GetProperty("State").Deserialize<T>(Json)
                ?? throw new SavedGameException("The saved game is empty");
        }
        catch (SavedGameException)
        {
            throw;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new SavedGameException($"The saved game cannot be read: {ex.Message}", ex);
        }
    }

    private sealed record Envelope<T>(int Version, T State);
}
