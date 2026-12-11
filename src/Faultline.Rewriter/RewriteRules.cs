using System.Collections.Immutable;
using AsmResolver.DotNet.Signatures;

namespace Faultline.Rewriter;

public sealed record RewriteRule(
    string SourceType,
    string SourceMethod,
    ImmutableArray<string> SourceParameterTypes,
    int GenericParameterCount,
    bool IsConstructor,
    bool IsInstanceMethod,
    string TargetType,
    string TargetMethod,
    bool IsGenericDeclaringType = false,
    bool IsValueTypeReceiver = false,
    bool CallvirtOnly = false,
    int DeclaringGenericParameterCount = 0);

public static class DefaultRewriteRules
{
    /// <summary>
    /// Opt-in rewrite rule replacing <c>new Random(int)</c> with <c>SimRandomHooks.CreateRandom(int)</c>.
    /// Enabled when <see cref="RewriteOptions.RewriteSeededRandom"/> is <see langword="true"/> so libraries that
    /// cache seeded <see cref="Random"/> instances in <c>static</c> or <c>[ThreadStatic]</c> fields (such as
    /// <c>netstandard2.0</c> thread-local RNG wrappers) do not leak PRNG state across simulation runs.
    /// </summary>
    public static RewriteRule SeededRandomRule { get; } =
        Ctor("System.Random", ["System.Int32"], "Faultline.Interception.SimRandomHooks", "CreateRandom");

    public static IReadOnlyList<RewriteRule> All { get; } =
    [
        .. TimeAndRandomRewriteRules.Rules,
        .. SchedulerRewriteRules.Rules,
        .. NetworkRewriteRules.Rules,
        .. FileRewriteRules.Rules,
    ];

    public static string FormatTypeSignature(TypeSignature signature) => signature switch
    {
        GenericParameterSignature gp => gp.ParameterType == GenericParameterType.Method
            ? $"!!{gp.Index}"
            : $"!{gp.Index}",
        GenericInstanceTypeSignature g => $"{g.GenericType.FullName}<{string.Join(",", g.TypeArguments.Select(FormatTypeSignature))}>",
        SzArrayTypeSignature arr => $"{FormatTypeSignature(arr.BaseType)}[]",
        ByReferenceTypeSignature byRef => $"{FormatTypeSignature(byRef.BaseType)}&",
        _ => signature.FullName,
    };

    internal static RewriteRule Call(
        string sourceType,
        string sourceMethod,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, GenericParameterCount: 0, IsConstructor: false, IsInstanceMethod: false, targetType, targetMethod);

    internal static RewriteRule InstanceCall(
        string sourceType,
        string sourceMethod,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, GenericParameterCount: 0, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod);

    internal static RewriteRule VirtualInstanceCall(
        string sourceType,
        string sourceMethod,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, GenericParameterCount: 0, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod, CallvirtOnly: true);

    internal static RewriteRule GenericCall(
        string sourceType,
        string sourceMethod,
        int genericParamCount,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, genericParamCount, IsConstructor: false, IsInstanceMethod: false, targetType, targetMethod);

    internal static RewriteRule GenericInstanceCall(
        string sourceType,
        string sourceMethod,
        int genericParamCount,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, genericParamCount, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod);

    internal static RewriteRule ValueTypeInstanceCall(
        string sourceType,
        string sourceMethod,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, GenericParameterCount: 0, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod, IsValueTypeReceiver: true);

    internal static RewriteRule GenericTypeInstanceCall(
        string sourceType,
        string sourceMethod,
        int genericParamCount,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod,
        bool isValueTypeReceiver = false)
        => new(sourceType, sourceMethod, paramTypes, genericParamCount, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod, IsGenericDeclaringType: true, IsValueTypeReceiver: isValueTypeReceiver, DeclaringGenericParameterCount: genericParamCount);

    internal static RewriteRule GenericTypeGenericInstanceCall(
        string sourceType,
        string sourceMethod,
        int declaringGenericParamCount,
        int methodGenericParamCount,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, declaringGenericParamCount + methodGenericParamCount, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod, IsGenericDeclaringType: true, DeclaringGenericParameterCount: declaringGenericParamCount);

    internal static RewriteRule Ctor(
        string sourceType,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, ".ctor", paramTypes, GenericParameterCount: 0, IsConstructor: true, IsInstanceMethod: false, targetType, targetMethod);

    internal static RewriteRule GenericTypeCtor(
        string sourceType,
        int declaringGenericParamCount,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, ".ctor", paramTypes, declaringGenericParamCount, IsConstructor: true, IsInstanceMethod: false, targetType, targetMethod, IsGenericDeclaringType: true, DeclaringGenericParameterCount: declaringGenericParamCount);
}
