using System.Globalization;

namespace DedupTool;

/// <summary>
/// Suppresses duplicate families in a batch. A family is a top-level document
/// (email or loose file) plus everything beneath it. Duplicates are decided per
/// family, so an attachment is never dropped from a surviving email.
/// </summary>
public static class Deduper
{
    private const string FieldSeparator = "\u001f";
    private const string DocParent ="email";
    public static DedupResult Run(Batch batch)
    {
        var byId = new Dictionary<string, Document>();
        foreach (var d in batch.Documents)
        {
            byId[d.DocId] = d;
        }

        // Group every document under its top-level document (the family root).
        var familyOf = new Dictionary<string, List<Document>>();
        foreach (var d in batch.Documents)
        {
            var root = RootOf(d, byId);
            if (!familyOf.TryGetValue(root.DocId, out var members))
            {
                familyOf[root.DocId] = members = new List<Document>();
            }
            members.Add(d);
        }

        // Of the families sharing a duplicate key, keep the lowest root DocId so the
        // result does not depend on input order.
        var winners = new Dictionary<string, string>();
        var keyOf = new Dictionary<string, string>();
        foreach (var (rootId, members) in familyOf)
        {
            var key = FamilyKey(byId[rootId], members);
            keyOf[rootId] = key;
            if (!winners.TryGetValue(key, out var current) || string.CompareOrdinal(rootId, current) < 0)
            {
                winners[key] = rootId;
            }
        }

        var rows = new List<LoadFileRow>();
        foreach (var (rootId, members) in familyOf)
        {
            var theWinners = winners[keyOf[rootId]];
            if (theWinners != rootId)
            {
                continue;
            }

            var sentDate = FormatUtc(byId[rootId].SentDate);
            foreach (var d in members)
            {
                rows.Add(new LoadFileRow
                {
                    DocId = d.DocId,
                    FamilyId = rootId,
                    ParentId = d.ParentId ?? "",
                    Custodian = d.Custodian,
                    DocType = d.DocType,
                    FileName = d.FileName,
                    SentDate = sentDate,
                    Hash = d.Sha256,
                });
            }
        }

        rows.Sort((a, b) => string.CompareOrdinal(a.DocId, b.DocId));
        return new DedupResult(rows, batch.Documents.Count - rows.Count);
    }

    private static Document RootOf(Document d, Dictionary<string, Document> byId)
    {
       var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = d;

        while (!string.IsNullOrEmpty(current.DocId) && visited.Add(current.DocId))
        {
            if (string.IsNullOrEmpty(current.ParentId))
            {
                break;
            }

            if (!byId.TryGetValue(current.ParentId, out var parent))
            {
                break;
            }

            current = parent;
        }

        return current;
    }

    private static string FamilyKey(Document root, List<Document> members)
    {
        if (root.DocType != DocParent)
        {
            return "file|" + root.Sha256;
        }

        // Raw bytes differ between mailboxes, so compare the message itself.
        var to = (root.To ?? new List<string>()).Select(t => t.Trim().ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal);
        var attachments = members.Where(m => m != root).Select(m => m.Sha256).Order(StringComparer.Ordinal);
        return string.Join(FieldSeparator,
            DocParent,
            FormatUtc(root.SentDate),
            (root.From ?? "").Trim().ToLowerInvariant(),
            string.Join(";", to),
            (root.Subject ?? "").Trim(),
            (root.Body ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim(),
            string.Join(";", attachments));
    }

    private static string FormatUtc(string? iso)
    {
        if (string.IsNullOrEmpty(iso))
        {
            return "";
        }
        return DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture)
            .UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }
}
