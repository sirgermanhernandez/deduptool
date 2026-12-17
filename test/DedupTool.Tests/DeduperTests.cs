using DedupTool;
using Xunit;

namespace DedupTool.Tests;

public class DeduperTests
{
    private static Document Loose(string id, string custodian, string hash) => new()
    {
        DocId = id, Custodian = custodian, DocType = "loose", FileName = id + ".txt", Sha256 = hash, SizeBytes = 10,
    };

    private static Document Email(string id, string custodian, string subject, string sent, string hash, string body = "body") => new()
    {
        DocId = id, Custodian = custodian, DocType = "email", FileName = id + ".eml", Sha256 = hash, SizeBytes = 10,
        SentDate = sent, From = "a@x.com", To = new() { "b@x.com", "c@x.com" }, Subject = subject, Body = body,
    };

    private static Document Attachment(string id, string parent, string hash) => new()
    {
        DocId = id, Custodian = "c", DocType = "attachment", ParentId = parent, FileName = id + ".bin", Sha256 = hash, SizeBytes = 10,
    };

    [Fact]
    public void IdenticalLooseDocuments_SecondIsSuppressed()
    {
        var batch = new Batch
        {
            Documents = new() { Loose("A", "c1", "h1"), Loose("B", "c2", "h1") },
        };

        var result = Deduper.Run(batch);

        Assert.Single(result.Rows);
        Assert.Equal("A", result.Rows[0].DocId);
        Assert.Equal(1, result.Suppressed);
    }

    [Fact]
    public void DistinctDocuments_AllKept()
    {
        var batch = new Batch
        {
            Documents = new() { Loose("A", "c1", "h1"), Loose("B", "c1", "h2") },
        };

        var result = Deduper.Run(batch);

        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(0, result.Suppressed);
    }

    [Fact]
    public void SharedAttachment_IsKeptInEverySurvivingEmail()
    {
        var batch = new Batch
        {
            Documents = new()
            {
                Email("E1", "c1", "Q3", "2024-03-05T10:00:00Z", "h-e1"),
                Attachment("A1", "E1", "pdf"),
                Email("E2", "c1", "FW", "2024-03-06T10:00:00Z", "h-e2"),
                Attachment("A2", "E2", "pdf"),
            },
        };

        var result = Deduper.Run(batch);

        Assert.Equal(4, result.Rows.Count);
        Assert.Contains(result.Rows, r => r.DocId == "A2" && r.FamilyId == "E2");
    }

    [Fact]
    public void SameEmailInTwoMailboxes_FamilySuppressedAsAWhole()
    {
        var sent = Email("E1", "sender", "Hi", "2024-03-05T14:22:00-05:00", "h1", body: "a\nb");
        var inbox = Email("E2", "recipient", "Hi", "2024-03-05T19:22:00Z", "h2", body: "a\r\nb");
        inbox.From = sent.From!.ToUpperInvariant();
        var batch = new Batch
        {
            Documents = new() { inbox, Attachment("A2", "E2", "pdf"), sent, Attachment("A1", "E1", "pdf") },
        };

        var result = Deduper.Run(batch);

        Assert.Equal(new[] { "A1", "E1" }, result.Rows.Select(r => r.DocId));
        Assert.Equal(2, result.Suppressed);
    }

    [Fact]
    public void SameEmailWithDifferentAttachments_IsNotADuplicate()
    {
        var batch = new Batch
        {
            Documents = new()
            {
                Email("E1", "c1", "Hi", "2024-03-05T10:00:00Z", "h1"),
                Attachment("A1", "E1", "pdf"),
                Email("E2", "c2", "Hi", "2024-03-05T10:00:00Z", "h2"),
            },
        };

        Assert.Equal(0, Deduper.Run(batch).Suppressed);
    }

    [Fact]
    public void NestedAttachments_UseTopLevelFamilyAndDate()
    {
        var batch = new Batch
        {
            Documents = new()
            {
                Email("E1", "c1", "Hi", "2024-03-05T09:00:00-05:00", "h1"),
                Attachment("A1", "E1", "inner-eml"),
                Attachment("A2", "A1", "pdf"),
            },
        };

        var rows = Deduper.Run(batch).Rows;

        Assert.All(rows, r => Assert.Equal("E1", r.FamilyId));
        Assert.All(rows, r => Assert.Equal("2024-03-05T14:00:00Z", r.SentDate));
    }

    [Fact]
    public void Output_DoesNotDependOnInputOrder()
    {
        var docs = new List<Document>
        {
            Email("E1", "c1", "Hi", "2024-03-05T10:00:00Z", "h1"),
            Attachment("A1", "E1", "pdf"),
            Email("E2", "c2", "Hi", "2024-03-05T10:00:00Z", "h2"),
            Attachment("A2", "E2", "pdf"),
            Loose("L1", "c1", "x"),
            Loose("L2", "c2", "x"),
        };

        var forward = LoadFileWriter.ToCsv(Deduper.Run(new Batch { Documents = docs }).Rows);
        var reversed = LoadFileWriter.ToCsv(Deduper.Run(new Batch { Documents = Enumerable.Reverse(docs).ToList() }).Rows);

        Assert.Equal(forward, reversed);
        Assert.DoesNotContain("L2", forward);
    }

    [Fact]
    public void LoadFile_QuotesFieldsContainingCommas()
    {
        var row = new LoadFileRow { DocId = "A", FileName = "a, \"b\".txt" };

        Assert.Contains("\"a, \"\"b\"\".txt\"", LoadFileWriter.ToCsv(new[] { row }));
    }

    [Fact]
    public void LoadFile_StartsWithFixedHeader()
    {
        var csv = LoadFileWriter.ToCsv(Array.Empty<LoadFileRow>());

        Assert.StartsWith("DocID,FamilyID,ParentID,Custodian,DocType,FileName,SentDate,Hash", csv);
    }
}
