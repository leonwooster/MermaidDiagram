namespace MermaidDiagramApp.Services
{
    /// <summary>Sequence diagram declaration keyword written by the canvas editor.</summary>
    public enum SequenceParticipantKind { Participant, Actor }

    /// <summary>ER relationship cardinality (one side).</summary>
    public enum ErCardinality { ExactlyOne, ZeroOrOne, OneOrMore, ZeroOrMore }

    /// <summary>Class diagram relationship kinds the canvas editor can write.</summary>
    public enum ClassRelationType { Inheritance, Composition, Aggregation, Association, Dependency, Realization }
}
