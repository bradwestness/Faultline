namespace Faultline.Interception;

/// <summary>
/// Applied to assemblies that have been instrumented by the Faultline IL rewriter
/// to ensure rewriting is idempotent across incremental builds.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class FaultlineRewrittenAttribute : Attribute;
