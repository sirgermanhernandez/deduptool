# Decisions

Keep this short and honest. Bullet points are fine. We read this before we read your code.

## Where the spec was unclear, contradictory, or silent

- **§3.4/§3.3 (global dedup) vs §4 (each custodian self-contained).** These conflict: suppressing mlee's copy of the Q3 email (and `policy.docx`) means mlee's set no longer contains it. I followed §3 (global dedup, lowest `DocID` survives) because the load file has no column to record "also held by". I did not ask. Considered: dedup per custodian only (satisfies §4 but makes §3.3 pointless, since sender and recipient are different custodians). **Needs a product decision**; the likely fix is an `AllCustodians` column, which the fixed column contract forbids without ingest-team coordination.
- **What makes two emails "the same" (§3.3).** Same UTC sent time, `from` (trimmed, case-insensitive), `to` (trimmed, case-insensitive, order-insensitive, distinct), `subject` (trimmed), body (CRLF/CR normalised to LF, trimmed), and same set of attachment hashes. Considered a Message-ID, but it is not in the input. Including attachment hashes means an email with a missing attachment is never treated as a duplicate of the full one (never lose context).
- **Attachment dedup (§3.2) vs family integrity (§3.5).** §3.2 is what caused INGEST-4471. I decided families win: attachments are never suppressed on their own, only with their whole family. §3.2 therefore applies only to top-level files.
- **Which copy survives.** Not specified. Lowest `DocID` (ordinal), so output is independent of input order (§6.1).
- **Row order.** Not significant; I sort by `DocID` for stable diffs.
- **Nested attachments.** `FamilyID` and `SentDate` come from the top-level document (walking `parentId`); `ParentID` stays the direct parent.
- **Load file `SentDate`.** Converted to UTC `YYYY-MM-DDTHH:MM:SSZ`; the starter emitted the raw offset string.
- **CSV quoting.** Spec is silent. I quote fields containing `,`, `"` or newlines so a file name with a comma cannot shift columns.
- **Summary line (§6.3).** "Suppressed" = in − out, which includes attachments of suppressed emails.

## What I changed and why

- **Root cause of INGEST-4471:** the old code suppressed every document with a repeated SHA-256, including attachments. `vendor-report.pdf` appears in DOC-000001 and DOC-000004 (and DOC-000011), so DOC-000005 was dropped and the forward arrived without its attachment. Dedup now works on whole families.
- [Deduper.cs](src/DedupTool/Deduper.cs): group documents by top-level root, compute a key per family (loose: hash; email: normalised message + attachment hashes), keep the lowest root `DocID` per key, emit all members of surviving families.
- [LoadFileWriter.cs](src/DedupTool/LoadFileWriter.cs): CSV escaping.
- [DeduperTests.cs](test/DedupTool.Tests/DeduperTests.cs): tests for the shared-attachment bug, cross-mailbox duplicate, differing attachments, nested family/date, input-order independence, CSV quoting.
- Sample batch: 16 in, 12 out, 4 suppressed (DOC-000009 family as a cross-mailbox duplicate of DOC-000001, plus DOC-000013). DOC-000005 is now kept.

## What I didn't get to

- §4 resolution (see above); no tests for it because the behaviour is undecided.
- No scale test at ~2M documents. The approach is a few dictionaries and one sort (O(n log n)); memory is the likely limit since the whole batch is deserialised in memory.
- No validation of bad input (missing parent, cycles, unparsable dates throw).
- Embedded emails (`docType` email with a parent) are treated as part of their family, not deduped on their own.
- Near-duplicates (e.g. mailbox-added footers, differing recipient lists such as BCC) are not detected.

## What I'd do next

- Get the §4 decision and, if needed, add a custodian-list column in coordination with ingest.
- Stream-parse the JSON and test with a generated 2M-document batch.
- Add input validation with clear errors.

## If you reimplemented in another language

Not applicable; kept C#/.NET 8.

## Working with the AI

- It followed the spec literally and produced a family-level design; I checked the result against the sample batch and verified the §3.3 pair (DOC-000001/DOC-000009) is detected.
- Warning: the spec's §3.2 and §4 invite a naive per-hash or per-custodian fix; neither is safe without the decisions above.
- Transcript to be exported and included with the submission.
