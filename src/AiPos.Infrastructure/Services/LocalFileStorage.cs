using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using Microsoft.AspNetCore.Hosting;

namespace AiPos.Infrastructure.Services;

/// <summary>Stores uploads under wwwroot/uploads/{tenant}/{folder}. Swap for Azure Blob in production.</summary>
public sealed class LocalFileStorage(IWebHostEnvironment env, ICurrentUser me) : IFileStorage
{
    public const long MaxBytes = 10 * 1024 * 1024;

    private static readonly HashSet<string> AllowedExtensions =
        [".jpg", ".jpeg", ".png", ".webp", ".gif", ".pdf", ".xlsx", ".csv", ".docx", ".txt"];

    public async Task<FileUploadResultDto> SaveAsync(Stream content, string fileName, string contentType, string folder, CancellationToken ct = default)
    {
        var tenantId = me.TenantId ?? throw new UnauthorizedException("Not signed in.");
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (!AllowedExtensions.Contains(ext))
            throw new BadRequestException($"File type {ext} is not allowed.");

        var safeFolder = new string(folder.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
        if (safeFolder.Length == 0) safeFolder = "files";

        var webRoot = env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot");
        var dir = Path.Combine(webRoot, "uploads", tenantId.ToString("N"), safeFolder);
        Directory.CreateDirectory(dir);

        var storedName = $"{Guid.NewGuid():N}{ext}";
        var path = Path.Combine(dir, storedName);

        await using (var file = File.Create(path))
        {
            await content.CopyToAsync(file, ct);
            if (file.Length > MaxBytes)
            {
                file.Close();
                File.Delete(path);
                throw new BadRequestException("File is larger than 10 MB.");
            }
        }

        var size = new FileInfo(path).Length;
        var url = $"/uploads/{tenantId:N}/{safeFolder}/{storedName}";
        return new FileUploadResultDto(url, Path.GetFileName(fileName), size, contentType);
    }
}
