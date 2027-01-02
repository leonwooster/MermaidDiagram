using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>Wiki vs local state of one diagram (§5.5).</summary>
    public enum WikiDriftState { InSync, WikiEdited, LocalEdited, Converged, Conflict, NoMetadata, Damaged, Missing }

    /// <summary>Classification with the three hashes (base = header sha256, wiki = extracted source, local = current diagram).</summary>
    public sealed record WikiDriftResult(WikiDriftState State, string? BaseHash, string? WikiHash, string? LocalHash, string Message, WikiExtractedDiagram? Block);

    /// <summary>
    /// v2.1 pure drift/conflict classifier (§5.5). Hashes are <see cref="PublishContentHasher"/> hashes
    /// (CRLF → LF, trailing whitespace trimmed), compared case-insensitively.
    /// </summary>
    public static class WikiDriftClassifier
    {
        /// <summary>The hash matrix. A null base means the block has no metadata; a null wiki hash means the block is missing.</summary>
        public static WikiDriftState Classify(string? baseHash, string? wikiHash, string? localHash)
        {
            if (wikiHash == null) return WikiDriftState.Missing;
            if (baseHash == null) return WikiDriftState.NoMetadata;
            var localHashValue = localHash ?? string.Empty;
            var wikiChanged = !Same(wikiHash, baseHash);
            var localChanged = !Same(localHashValue, baseHash);
            if (!wikiChanged && !localChanged) return WikiDriftState.InSync;
            if (wikiChanged && !localChanged) return WikiDriftState.WikiEdited;
            if (!wikiChanged) return WikiDriftState.LocalEdited;
            return Same(localHashValue, wikiHash) ? WikiDriftState.Converged : WikiDriftState.Conflict;
        }

        /// <summary>
        /// Classifies one extracted block against <paramref name="localSource"/>. A null block is
        /// <see cref="WikiDriftState.Missing"/>; a damaged / unsupported header or an id different from
        /// <paramref name="expectedDiagramId"/> is <see cref="WikiDriftState.Damaged"/>.
        /// </summary>
        public static WikiDriftResult Classify(WikiExtractedDiagram? block, string? localSource, string? expectedDiagramId = null)
        {
            var localHash = WikiRoundTripHeader.HashSource(localSource);
            if (block == null) return Result(WikiDriftState.Missing, null, null, localHash, null);
            var wikiHash = PublishContentHasher.Hash(block.Source);
            if (block.HeaderDamaged) return Result(WikiDriftState.Damaged, null, wikiHash, localHash, block);
            if (block.Header == null) return Result(WikiDriftState.NoMetadata, null, wikiHash, localHash, block);
            if (expectedDiagramId != null && !string.Equals(block.Header.DiagramId, expectedDiagramId, StringComparison.Ordinal))
                return Result(WikiDriftState.Damaged, block.Header.Sha256, wikiHash, localHash, block);
            var state = Classify(block.Header.Sha256, wikiHash, localHash);
            return Result(state, block.Header.Sha256, wikiHash, localHash, block);
        }

        /// <summary>Finds the block with <paramref name="diagramId"/> among <paramref name="blocks"/> (first match) and classifies it.</summary>
        public static WikiDriftResult ClassifyDocument(IReadOnlyList<WikiExtractedDiagram> blocks, string diagramId, string? localSource)
        {
            var block = (blocks ?? Array.Empty<WikiExtractedDiagram>())
                .FirstOrDefault(b => b.Header != null && string.Equals(b.Header.DiagramId, diagramId, StringComparison.Ordinal));
            return Classify(block, localSource, diagramId);
        }

        /// <summary>Plain words for the UI.</summary>
        public static string Describe(WikiDriftState state) => state switch
        {
            WikiDriftState.InSync => "Up to date",
            WikiDriftState.WikiEdited => "Edited on the wiki since your last push",
            WikiDriftState.LocalEdited => "Edited locally since your last push",
            WikiDriftState.Converged => "Both changed identically",
            WikiDriftState.Conflict => "Edited on the wiki and locally",
            WikiDriftState.NoMetadata => "No MermaidDiagram metadata: import as a new diagram",
            WikiDriftState.Damaged => "The metadata line is damaged: re-link it to a local diagram",
            WikiDriftState.Missing => "Not on the page yet: publish to create it",
            _ => state.ToString()
        };

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static WikiDriftResult Result(WikiDriftState state, string? baseHash, string? wikiHash, string? localHash, WikiExtractedDiagram? block) =>
            new(state, baseHash, wikiHash, localHash, Describe(state), block);
    }
}
