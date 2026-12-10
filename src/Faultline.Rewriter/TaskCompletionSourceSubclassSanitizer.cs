using AsmResolver.DotNet;
using AsmResolver.DotNet.Code.Cil;
using AsmResolver.DotNet.Signatures;
using AsmResolver.PE.DotNet.Cil;

namespace Faultline.Rewriter;

/// <summary>
/// Splices <c>SimSchedulerHooks.SanitizeTaskCreationOptions(TaskCreationOptions)</c> before
/// <c>call instance void TaskCompletionSource[.ctor]</c> base-constructor invocations in subclasses
/// (such as <c>TaskResultBox&lt;T&gt; : TaskCompletionSource&lt;T&gt;</c>), where <c>newobj</c> rewrite
/// rules do not fire and <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/> would
/// otherwise escape <c>Task.WhenAll</c>/<c>Task.WhenAny</c> continuations onto the real ThreadPool.
/// </summary>
internal static class TaskCompletionSourceSubclassSanitizer
{
    public static IMethodDefOrRef ResolveSanitizer(ModuleDefinition faultlineModule, ReferenceImporter importer)
    {
        var hooksType = faultlineModule.TopLevelTypes.FirstOrDefault(t => t.FullName == "Faultline.Interception.SimSchedulerHooks")
            ?? throw new InvalidOperationException("Target hook type 'Faultline.Interception.SimSchedulerHooks' not found in Faultline assembly.");
        var method = hooksType.Methods.FirstOrDefault(m =>
            m.Name == "SanitizeTaskCreationOptions"
            && m.Parameters.Count == 1
            && m.Parameters[0].ParameterType.FullName == "System.Threading.Tasks.TaskCreationOptions")
            ?? throw new InvalidOperationException("Method 'SimSchedulerHooks.SanitizeTaskCreationOptions(TaskCreationOptions)' not found in Faultline assembly.");
        return importer.ImportMethod(method);
    }

    public static int SanitizeMethodBody(CilMethodBody body, IMethodDefOrRef sanitizerMethod)
    {
        var instructions = body.Instructions;
        var count = 0;

        for (var i = 0; i < instructions.Count; i++)
        {
            var instruction = instructions[i];
            if (instruction.OpCode != CilOpCodes.Call
                || instruction.Operand is not IMethodDefOrRef methodRef
                || !IsTaskCompletionSourceOptionsBaseCtor(methodRef))
            {
                continue;
            }

            if (count == 0)
            {
                instructions.ExpandMacros();
            }

            // Mutate in-place so existing branch targets and exception handler boundaries land on the sanitizer.
            var original = new CilInstruction(instruction.OpCode, instruction.Operand);
            instruction.OpCode = CilOpCodes.Call;
            instruction.Operand = sanitizerMethod;
            instructions.Insert(i + 1, original);
            i++;
            count++;
        }

        if (count > 0)
        {
            instructions.OptimizeMacros();
            instructions.CalculateOffsets();
        }
        return count;
    }

    private static bool IsTaskCompletionSourceOptionsBaseCtor(IMethodDefOrRef methodRef)
    {
        if (methodRef.Name != ".ctor" || methodRef.Signature is not MethodSignature { ParameterTypes.Count: 1 or 2 } sig)
        {
            return false;
        }

        var lastParam = sig.ParameterTypes[^1].FullName;
        if (lastParam != "System.Threading.Tasks.TaskCreationOptions")
        {
            return false;
        }

        var declaringName = methodRef.DeclaringType is TypeSpecification { Signature: GenericInstanceTypeSignature genericDecl }
            ? genericDecl.GenericType.FullName
            : methodRef.DeclaringType?.FullName;

        return declaringName is "System.Threading.Tasks.TaskCompletionSource" or "System.Threading.Tasks.TaskCompletionSource`1";
    }
}
