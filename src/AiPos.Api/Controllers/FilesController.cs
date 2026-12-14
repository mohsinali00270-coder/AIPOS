using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AiPos.Api.Controllers;

/// <summary>Uploads for product images and File-type custom fields. Returns a URL to store.</summary>
[ApiController]
[Route("api/files")]
[Authorize]
public sealed class FilesController(IFileStorage storage) : ControllerBase
{
    [HttpPost, RequestSizeLimit(11 * 1024 * 1024)]
    public async Task<FileUploadResultDto> Upload(IFormFile file, [FromQuery] string folder = "files", CancellationToken ct = default)
    {
        if (file.Length == 0) throw new BadRequestException("The file is empty.");
        await using var stream = file.OpenReadStream();
        return await storage.SaveAsync(stream, file.FileName, file.ContentType, folder, ct);
    }
}
