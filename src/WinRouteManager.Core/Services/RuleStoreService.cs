using System.Text.Json;
using WinRouteManager.Core.Models;

namespace WinRouteManager.Core.Services;

public sealed class AppRuleDocument
{
    public int SchemaVersion { get; set; } = 1;
    public List<ManagedRule> Rules { get; set; } = new();
    public List<string> RecentQueries { get; set; } = new();
}

/// <summary>
/// 本地自定义规则与最近查询记录的 JSON 持久化管理（默认存放于 %LocalAppData%\WinRouteManager\rules.json）。
/// </summary>
public sealed class RuleStoreService
{
    private const int MaxRecentQueries = 12;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private AppRuleDocument _doc = new();

    public string StoreFilePath { get; }

    public RuleStoreService(string? customFilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(customFilePath))
        {
            StoreFilePath = customFilePath;
        }
        else
        {
            string baseDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinRouteManager");
            StoreFilePath = Path.Combine(baseDir, "rules.json");
        }

        Load();
    }

    public IReadOnlyList<ManagedRule> GetRules()
    {
        lock (_gate)
        {
            return _doc.Rules.Select(CloneRule).ToList();
        }
    }

    public IReadOnlyList<string> GetRecentQueries()
    {
        lock (_gate)
        {
            return _doc.RecentQueries.ToList();
        }
    }

    public void AddRecentQuery(string targetIp)
    {
        if (string.IsNullOrWhiteSpace(targetIp)) return;

        lock (_gate)
        {
            string normalized = targetIp.Trim();
            _doc.RecentQueries.RemoveAll(q => string.Equals(q, normalized, StringComparison.OrdinalIgnoreCase));
            _doc.RecentQueries.Insert(0, normalized);
            if (_doc.RecentQueries.Count > MaxRecentQueries)
            {
                _doc.RecentQueries.RemoveRange(MaxRecentQueries, _doc.RecentQueries.Count - MaxRecentQueries);
            }
            SaveInternal();
        }
    }

    public ManagedRule? FindRuleByDestination(string destinationIp, byte prefixLength)
    {
        lock (_gate)
        {
            var found = _doc.Rules.FirstOrDefault(r =>
                string.Equals(r.DestinationIp, destinationIp, StringComparison.OrdinalIgnoreCase) &&
                r.PrefixLength == prefixLength);
            return found == null ? null : CloneRule(found);
        }
    }

    public void UpsertRule(ManagedRule rule)
    {
        lock (_gate)
        {
            int idx = _doc.Rules.FindIndex(r =>
                string.Equals(r.DestinationIp, rule.DestinationIp, StringComparison.OrdinalIgnoreCase) &&
                r.PrefixLength == rule.PrefixLength);

            rule.UpdatedAtUtc = DateTime.UtcNow;
            if (idx >= 0)
            {
                rule.Id = _doc.Rules[idx].Id;
                rule.CreatedAtUtc = _doc.Rules[idx].CreatedAtUtc;
                _doc.Rules[idx] = CloneRule(rule);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(rule.Id))
                {
                    rule.Id = Guid.NewGuid().ToString("N");
                }
                rule.CreatedAtUtc = DateTime.UtcNow;
                _doc.Rules.Insert(0, CloneRule(rule));
            }

            SaveInternal();
        }
    }

    public bool RemoveRule(string destinationIp, byte prefixLength)
    {
        lock (_gate)
        {
            int removed = _doc.Rules.RemoveAll(r =>
                string.Equals(r.DestinationIp, destinationIp, StringComparison.OrdinalIgnoreCase) &&
                r.PrefixLength == prefixLength);

            if (removed > 0)
            {
                SaveInternal();
                return true;
            }
            return false;
        }
    }

    public void ExportToFile(string filePath)
    {
        lock (_gate)
        {
            string json = JsonSerializer.Serialize(_doc, JsonOptions);
            File.WriteAllText(filePath, json);
        }
    }

    public int ImportFromFile(string filePath)
    {
        string json = File.ReadAllText(filePath);
        var imported = JsonSerializer.Deserialize<AppRuleDocument>(json, JsonOptions);
        if (imported?.Rules == null)
        {
            return 0;
        }

        int count = 0;
        foreach (var rule in imported.Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.DestinationIp)) continue;
            UpsertRule(rule);
            count++;
        }
        return count;
    }

    public void Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(StoreFilePath))
                {
                    _doc = new AppRuleDocument();
                    return;
                }

                string json = File.ReadAllText(StoreFilePath);
                _doc = JsonSerializer.Deserialize<AppRuleDocument>(json, JsonOptions) ?? new AppRuleDocument();
                _doc.Rules ??= new List<ManagedRule>();
                _doc.RecentQueries ??= new List<string>();
            }
            catch
            {
                _doc = new AppRuleDocument();
            }
        }
    }

    private void SaveInternal()
    {
        try
        {
            string? dir = Path.GetDirectoryName(StoreFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(_doc, JsonOptions);
            File.WriteAllText(StoreFilePath, json);
        }
        catch
        {
            // 磁盘写入失败时不中断核心路由操作
        }
    }

    private static ManagedRule CloneRule(ManagedRule r) => new()
    {
        Id = r.Id,
        DestinationIp = r.DestinationIp,
        PrefixLength = r.PrefixLength,
        AdapterLuid = r.AdapterLuid,
        AdapterName = r.AdapterName,
        AdapterDescription = r.AdapterDescription,
        AdapterKind = r.AdapterKind,
        NextHop = r.NextHop,
        Metric = r.Metric,
        SyncWindowsPersistentStore = r.SyncWindowsPersistentStore,
        Note = r.Note,
        CreatedAtUtc = r.CreatedAtUtc,
        UpdatedAtUtc = r.UpdatedAtUtc,
        Status = r.Status,
        StatusDetail = r.StatusDetail
    };
}
