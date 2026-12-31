using System;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Identifies one preview render request: a monotonically increasing render ID plus the
/// document (tab) it was issued for.
/// </summary>
public readonly record struct RenderTicket(long RenderId, Guid DocumentId);

/// <summary>
/// Issues monotonically increasing render IDs and decides whether a render result is still
/// current. Only the most recently issued request may be applied; results for older requests
/// (superseded by a newer edit, a tab switch or a cleared document) and duplicate or
/// out-of-order completions are rejected. Thread-safe and UI-independent.
/// </summary>
public sealed class RenderRequestTracker
{
    private readonly object _gate = new();
    private long _latestRenderId;
    private Guid _latestDocumentId;
    private long _lastCompletedRenderId;

    /// <summary>
    /// The most recently issued render ID (0 before the first request).
    /// </summary>
    public long LatestRenderId
    {
        get { lock (_gate) return _latestRenderId; }
    }

    /// <summary>
    /// The document the most recent request was issued for.
    /// </summary>
    public Guid LatestDocumentId
    {
        get { lock (_gate) return _latestDocumentId; }
    }

    /// <summary>
    /// The render ID of the last accepted completion (0 if none).
    /// </summary>
    public long LastCompletedRenderId
    {
        get { lock (_gate) return _lastCompletedRenderId; }
    }

    /// <summary>
    /// Issues a new render ID for <paramref name="documentId"/>, superseding every earlier request.
    /// </summary>
    public RenderTicket Begin(Guid documentId)
    {
        lock (_gate)
        {
            _latestRenderId++;
            _latestDocumentId = documentId;
            return new RenderTicket(_latestRenderId, documentId);
        }
    }

    /// <summary>
    /// True when <paramref name="renderId"/> is the most recently issued request.
    /// </summary>
    public bool IsCurrent(long renderId)
    {
        lock (_gate)
        {
            return renderId > 0 && renderId == _latestRenderId;
        }
    }

    /// <summary>
    /// True when <paramref name="ticket"/> is the most recently issued request and still targets
    /// the same document.
    /// </summary>
    public bool IsCurrent(RenderTicket ticket)
    {
        lock (_gate)
        {
            return ticket.RenderId > 0
                && ticket.RenderId == _latestRenderId
                && ticket.DocumentId == _latestDocumentId;
        }
    }

    /// <summary>
    /// Records a completed render. Returns true only for the current request's first completion;
    /// stale (superseded), unknown (never issued), duplicate and out-of-order results return false.
    /// </summary>
    public bool TryComplete(long renderId)
    {
        lock (_gate)
        {
            if (renderId <= 0 || renderId != _latestRenderId || renderId <= _lastCompletedRenderId)
            {
                return false;
            }

            _lastCompletedRenderId = renderId;
            return true;
        }
    }

    /// <summary>
    /// Supersedes all outstanding requests without starting a render (e.g. the document was
    /// cleared). Returns the ticket that now represents the latest state.
    /// </summary>
    public RenderTicket Invalidate(Guid documentId) => Begin(documentId);
}
