using System.Runtime.CompilerServices;

// Lets the test project assert internal invariants (the power-action gate boundary).
// ApprovalToken's constructor stays internal — tests can see it, production code can't.
[assembly: InternalsVisibleTo("Aegis.Tests")]
