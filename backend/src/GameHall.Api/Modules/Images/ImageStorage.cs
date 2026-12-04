using Microsoft.Extensions.Options;

namespace GameHall.Api.Modules.Images;

public sealed class StorageOptions
{
    /// <summary>Pasta das imagens. Em produção é um volume (Storage__ImagesPath=/data/images).</summary>
    public string ImagesPath { get; set; } = Path.Combine(Path.GetTempPath(), "gamehall-images");
}

/// <summary>Onde ficam os ficheiros das imagens. Interface própria para trocar o disco por S3/Blob sem mexer no resto.</summary>
public interface IImageStorage
{
    Task SaveAsync(string name, byte[] data, CancellationToken ct);

    /// <summary>Null se o ficheiro não existir.</summary>
    Task<byte[]?> ReadAsync(string name, CancellationToken ct);

    Task DeleteAsync(string name, CancellationToken ct);
}

public sealed class LocalImageStorage(IOptions<StorageOptions> options) : IImageStorage
{
    private readonly string _root = Path.GetFullPath(options.Value.ImagesPath);

    // Só nomes simples (letras, números, _ - .): nunca deixa sair da pasta.
    private string PathOf(string name)
    {
        if (name.Length == 0 || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')) || name.Contains(".."))
        {
            throw new ArgumentException("Nome de ficheiro inválido.", nameof(name));
        }

        return Path.Combine(_root, name);
    }

    public async Task SaveAsync(string name, byte[] data, CancellationToken ct)
    {
        Directory.CreateDirectory(_root);
        var path = PathOf(name);
        var tmp = path + ".tmp";
        await File.WriteAllBytesAsync(tmp, data, ct);
        File.Move(tmp, path, overwrite: true);
    }

    public async Task<byte[]?> ReadAsync(string name, CancellationToken ct)
    {
        var path = PathOf(name);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, ct) : null;
    }

    public Task DeleteAsync(string name, CancellationToken ct)
    {
        var path = PathOf(name);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }
}
