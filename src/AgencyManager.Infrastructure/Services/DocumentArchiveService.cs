using System.Text;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Interfaces;
using AgencyManager.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Services;

public sealed class DocumentArchiveNotifier
{
    public event Action? OnDocumentsChanged;
    public Guid? LastSavedDocumentId { get; private set; }

    public void NotifyChanged(Guid? savedId = null)
    {
        LastSavedDocumentId = savedId;
        OnDocumentsChanged?.Invoke();
    }
}

public sealed record SaveDocumentRequest(
    string Title,
    string FileName,
    byte[] Bytes,
    string Category = "Contract",
    string LanguageCode = "ar",
    string MimeType = "application/pdf",
    string ReferenceCode = "",
    Guid? ClientId = null,
    string ClientName = "",
    Guid? ContractId = null,
    string CreatedByUser = "",
    string Notes = "");

/// <summary>
/// خدمة أرشفة المستندات الداخلية:
/// تحفظ كل عقد أو فاتورة أو كشف حساب مُصدر ذرّياً داخل مجلد مُدار في النظام مع سجل فهرسة في SQLite،
/// بدلاً من تشتيتها في تنزيلات المتصفح العشوائية، مع حماية صارمة ضد Path Traversal.
/// </summary>
public sealed class DocumentArchiveService
{
    private readonly AppDbContext _db;
    private readonly IDbContextFactory<AppDbContext>? _dbFactory;
    private readonly DocumentArchiveNotifier? _notifier;

    public string ArchiveRootDirectory { get; }

    public DocumentArchiveService(
        AppDbContext db,
        SecurityStorageOptions storageOptions,
        DocumentArchiveNotifier? notifier = null,
        IDbContextFactory<AppDbContext>? dbFactory = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _notifier = notifier;
        _dbFactory = dbFactory;

        var dbPath = storageOptions?.SqliteDbPath;
        var baseDir = (!string.IsNullOrWhiteSpace(dbPath) &&
                       !string.Equals(dbPath.Trim(), ":memory:", StringComparison.OrdinalIgnoreCase))
            ? Path.GetDirectoryName(Path.GetFullPath(dbPath)) ?? AppDomain.CurrentDomain.BaseDirectory
            : Path.Combine(Path.GetTempPath(), "VividPulseDocuments");

        ArchiveRootDirectory = Path.GetFullPath(Path.Combine(baseDir, "Documents"));
    }

    public static void EnsureLocalArchiveSchema(SqliteConnection conn)
    {
        ArgumentNullException.ThrowIfNull(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS "ArchivedDocuments" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_ArchivedDocuments" PRIMARY KEY,
                "Title" TEXT NOT NULL DEFAULT '',
                "FileName" TEXT NOT NULL DEFAULT '',
                "RelativePath" TEXT NOT NULL DEFAULT '',
                "Category" TEXT NOT NULL DEFAULT 'Contract',
                "LanguageCode" TEXT NOT NULL DEFAULT 'ar',
                "MimeType" TEXT NOT NULL DEFAULT 'application/pdf',
                "FileSizeBytes" INTEGER NOT NULL DEFAULT 0,
                "ReferenceCode" TEXT NOT NULL DEFAULT '',
                "ClientId" TEXT NULL,
                "ClientName" TEXT NOT NULL DEFAULT '',
                "ContractId" TEXT NULL,
                "CreatedByUser" TEXT NOT NULL DEFAULT '',
                "CreatedAtUtc" TEXT NOT NULL,
                "Notes" TEXT NOT NULL DEFAULT ''
            );
            CREATE INDEX IF NOT EXISTS "IX_ArchivedDocuments_CreatedAtUtc" ON "ArchivedDocuments" ("CreatedAtUtc");
            CREATE INDEX IF NOT EXISTS "IX_ArchivedDocuments_Category_CreatedAtUtc" ON "ArchivedDocuments" ("Category", "CreatedAtUtc");
            """;
        cmd.ExecuteNonQuery();
    }

    public static string SanitizeFileName(string? rawName, string fallbackExt = ".pdf")
    {
        var ext = fallbackExt.Equals(".html", StringComparison.OrdinalIgnoreCase) ? ".html" : ".pdf";
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return $"Document_{DateTime.Now:yyyyMMdd_HHmmss}{ext}";
        }

        var nameOnly = Path.GetFileName(rawName.Replace('\\', '/')).Trim();
        var rawExt = Path.GetExtension(nameOnly);
        if (rawExt.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
            rawExt.Equals(".htm", StringComparison.OrdinalIgnoreCase))
        {
            ext = ".html";
        }
        else if (rawExt.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            ext = ".pdf";
        }

        var stem = Path.GetFileNameWithoutExtension(nameOnly);
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var sb = new StringBuilder(stem.Length);
        foreach (var ch in stem)
        {
            if (invalid.Contains(ch) || ch is '/' or '\\' or ':') sb.Append('_');
            else sb.Append(ch);
        }

        var cleanStem = sb.ToString().Replace("..", "_", StringComparison.Ordinal).Trim(' ', '.', '_');
        if (string.IsNullOrWhiteSpace(cleanStem))
        {
            cleanStem = $"Document_{DateTime.Now:yyyyMMdd_HHmmss}";
        }
        if (cleanStem.Length > 100)
        {
            cleanStem = cleanStem[..100];
        }

        return cleanStem + ext;
    }

    public string ResolveSafeFullPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new UnauthorizedAccessException("مسار الملف المؤرشف غير صالح.");

        var normalized = relativePath.Replace('\\', '/').Trim();
        if (normalized.StartsWith('/') || Path.IsPathRooted(relativePath))
            throw new UnauthorizedAccessException("يُمنع استخدام المسارات المطلقة خارج مجلد الأرشيف.");

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(s => s is "." or ".." || s.Contains(':')))
            throw new UnauthorizedAccessException("تم حظر محاولة الخروج عن نطاق مجلد الأرشيف.");

        var rootFull = Path.GetFullPath(ArchiveRootDirectory);
        var rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        var combined = Path.GetFullPath(Path.Combine(rootFull, Path.Combine(segments)));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!combined.StartsWith(rootWithSep, comparison))
            throw new UnauthorizedAccessException("المسار الناتج يقع خارج مجلد الأرشيف المحمي.");

        return combined;
    }

    public const long MaxArchiveDocumentBytes = 50L * 1024L * 1024L;

    public async Task<ArchivedDocument> SaveDocumentAsync(SaveDocumentRequest req)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (req.Bytes == null || req.Bytes.Length == 0)
            throw new ArgumentException("محتوى الملف فارغ.", nameof(req));
        if (req.Bytes.LongLength > MaxArchiveDocumentBytes)
            throw new ArgumentException("حجم المستند يتجاوز الحد الأقصى المسموح (50 ميجابايت).", nameof(req));

        var category = NormalizeCategory(req.Category);
        var ext = req.MimeType.Contains("html", StringComparison.OrdinalIgnoreCase) ? ".html" : ".pdf";
        var safeName = SanitizeFileName(req.FileName, ext);
        var folderSegment = category switch
        {
            "Contract" => "Contracts",
            "Invoice" => "Invoices",
            "Statement" => "Statements",
            "Quote" => "Quotes",
            "Digest" => "Digests",
            "Portal" => "Portals",
            _ => "Other"
        };

        var yearMonth = DateTime.Now.ToString("yyyy-MM");
        var id = Guid.NewGuid();
        var uniqueDiskName = $"{Path.GetFileNameWithoutExtension(safeName)}_{id.ToString("N")[..6]}{Path.GetExtension(safeName)}";
        var relPath = $"{folderSegment}/{yearMonth}/{uniqueDiskName}";
        var fullPath = ResolveSafeFullPath(relPath);

        Directory.CreateDirectory(ArchiveRootDirectory);
        AtomicFileWriter.WriteAllBytesAtomic(fullPath, req.Bytes);

        var entity = new ArchivedDocument
        {
            Id = id,
            Title = string.IsNullOrWhiteSpace(req.Title) ? Path.GetFileNameWithoutExtension(safeName) : req.Title.Trim(),
            FileName = safeName,
            RelativePath = relPath,
            Category = category,
            LanguageCode = string.IsNullOrWhiteSpace(req.LanguageCode) ? "ar" : req.LanguageCode.Trim().ToLowerInvariant(),
            MimeType = string.IsNullOrWhiteSpace(req.MimeType) ? (ext == ".html" ? "text/html" : "application/pdf") : req.MimeType.Trim(),
            FileSizeBytes = req.Bytes.LongLength,
            ReferenceCode = req.ReferenceCode?.Trim() ?? string.Empty,
            ClientId = req.ClientId,
            ClientName = req.ClientName?.Trim() ?? string.Empty,
            ContractId = req.ContractId,
            CreatedByUser = req.CreatedByUser?.Trim() ?? string.Empty,
            CreatedAtUtc = DateTime.UtcNow,
            Notes = req.Notes?.Trim() ?? string.Empty
        };

        try
        {
            if (_dbFactory != null)
            {
                await using var ctx = await _dbFactory.CreateDbContextAsync();
                ctx.ArchivedDocuments.Add(entity);
                await ctx.SaveChangesAsync();
            }
            else
            {
                _db.ArchivedDocuments.Add(entity);
                await _db.SaveChangesAsync();
            }
        }
        catch
        {
            // ✅ تنظيف الملف من القرص عند فشل حفظ السجل في قاعدة البيانات
            try { if (File.Exists(fullPath)) File.Delete(fullPath); } catch { }
            throw;
        }

        _notifier?.NotifyChanged(entity.Id);
        return entity;
    }

    public async Task<List<ArchivedDocument>> ListDocumentsAsync(
        string? category = null,
        string? search = null,
        string? languageCode = null)
    {
        List<ArchivedDocument> all;
        if (_dbFactory != null)
        {
            await using var ctx = await _dbFactory.CreateDbContextAsync();
            all = await ctx.ArchivedDocuments.AsNoTracking()
                .OrderByDescending(d => d.CreatedAtUtc)
                .ToListAsync();
        }
        else
        {
            all = await _db.ArchivedDocuments.AsNoTracking()
                .OrderByDescending(d => d.CreatedAtUtc)
                .ToListAsync();
        }

        IEnumerable<ArchivedDocument> q = all;
        if (!string.IsNullOrWhiteSpace(category) && !category.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            q = q.Where(d => d.Category.Equals(category.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(languageCode) && !languageCode.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            q = q.Where(d => d.LanguageCode.Equals(languageCode.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            q = q.Where(d =>
                d.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.FileName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.ClientName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.ReferenceCode.Contains(term, StringComparison.OrdinalIgnoreCase));
        }
        return q.ToList();
    }

    public async Task<int> GetCountAsync()
    {
        if (_dbFactory != null)
        {
            await using var ctx = await _dbFactory.CreateDbContextAsync();
            return await ctx.ArchivedDocuments.CountAsync();
        }
        return await _db.ArchivedDocuments.CountAsync();
    }

    public async Task<ArchivedDocument?> GetByIdAsync(Guid id)
    {
        if (_dbFactory != null)
        {
            await using var ctx = await _dbFactory.CreateDbContextAsync();
            return await ctx.ArchivedDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id);
        }
        return await _db.ArchivedDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id);
    }

    public string? GetSafePhysicalPath(ArchivedDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var full = ResolveSafeFullPath(doc.RelativePath);
        return File.Exists(full) ? full : null;
    }

    public async Task<byte[]?> ReadDocumentBytesAsync(Guid id)
    {
        var doc = await GetByIdAsync(id);
        if (doc == null) return null;
        var full = ResolveSafeFullPath(doc.RelativePath);
        if (!File.Exists(full)) return null;
        return await File.ReadAllBytesAsync(full);
    }

    public async Task<bool> DeleteDocumentAsync(Guid id)
    {
        ArchivedDocument? doc;
        if (_dbFactory != null)
        {
            await using var ctx = await _dbFactory.CreateDbContextAsync();
            doc = await ctx.ArchivedDocuments.FirstOrDefaultAsync(d => d.Id == id);
            if (doc == null) return false;
            ctx.ArchivedDocuments.Remove(doc);
            await ctx.SaveChangesAsync();
        }
        else
        {
            doc = await _db.ArchivedDocuments.FirstOrDefaultAsync(d => d.Id == id);
            if (doc == null) return false;
            _db.ArchivedDocuments.Remove(doc);
            await _db.SaveChangesAsync();
        }

        try
        {
            var full = ResolveSafeFullPath(doc.RelativePath);
            if (File.Exists(full))
            {
                File.Delete(full);
            }
        }
        catch { }

        _notifier?.NotifyChanged();
        return true;
    }

    private static string NormalizeCategory(string? category) => category?.Trim().ToLowerInvariant() switch
    {
        "contract" => "Contract",
        "invoice" => "Invoice",
        "statement" => "Statement",
        "quote" => "Quote",
        "digest" => "Digest",
        "portal" => "Portal",
        _ => "Other"
    };
}
