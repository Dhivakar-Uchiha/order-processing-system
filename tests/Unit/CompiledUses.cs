using System.Reflection;
using System.Reflection.Emit;

namespace OrderProcessing.Tests.Unit;

/// <summary>What the compiled code of one type names. The way a name is written in the source makes no difference here.</summary>
public sealed class CompiledUses
{
    private const BindingFlags Own =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes).GetFields()
        .Select(field => (OpCode)field.GetValue(null)!).ToDictionary(code => code.Value);

    private CompiledUses(Type type) => ReadType(type);

    /// <summary>All types that are named, those inside an array, a list or a task too.</summary>
    public HashSet<Type> Types { get; } = [];

    /// <summary>The generic methods that are called, with their types, for example Set&lt;Product&gt;.</summary>
    public HashSet<MethodInfo> GenericCalls { get; } = [];

    public HashSet<string> Texts { get; } = [];

    /// <summary>The type itself and all types inside it. The compiler puts lambdas and async methods into types of their own.</summary>
    public static CompiledUses Of(Type type) => new(type);

    private void ReadType(Type type)
    {
        Add([type.BaseType, .. type.GetInterfaces(), .. type.GetGenericArguments().SelectMany(ConstraintsOf)]);
        foreach (var field in type.GetFields(Own))
        {
            Add(field.FieldType);
            if (field.IsLiteral && field.GetRawConstantValue() is string text)
            {
                Texts.Add(text);
            }
        }

        foreach (var method in type.GetMethods(Own).Cast<MethodBase>().Concat(type.GetConstructors(Own)))
        {
            Add(method);
            ReadBody(method);
        }

        foreach (var inner in type.GetNestedTypes(Own))
        {
            ReadType(inner);
        }
    }

    private void ReadBody(MethodBase method)
    {
        if (method.GetMethodBody() is not { } body)
        {
            return;
        }

        Add([.. body.LocalVariables.Select(local => local.LocalType)]);
        Add([.. body.ExceptionHandlingClauses.Where(clause => clause.Flags == ExceptionHandlingClauseOptions.Clause).Select(clause => clause.CatchType)]);

        // Each instruction is one or two bytes, followed by its operand. Only operands that name something are of interest.
        var code = body.GetILAsByteArray()!;
        for (var at = 0; at < code.Length;)
        {
            var isLong = code[at] == 0xFE;
            var instruction = OpCodesByValue[isLong ? (short)(0xFE00 | code[at + 1]) : code[at]];
            at += isLong ? 2 : 1;
            switch (instruction.OperandType)
            {
                case OperandType.InlineString:
                    Texts.Add(method.Module.ResolveString(BitConverter.ToInt32(code, at)));
                    break;
                case OperandType.InlineType or OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineTok:
                    Add(method.Module.ResolveMember(
                        BitConverter.ToInt32(code, at),
                        method.DeclaringType!.GetGenericArguments(),
                        method.IsGenericMethod ? method.GetGenericArguments() : null)!);
                    break;
            }

            at += instruction.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(code, at)),
                _ => 4,
            };
        }
    }

    private void Add(MemberInfo member)
    {
        switch (member)
        {
            case Type type:
                Add([type]);
                break;
            case FieldInfo field:
                Add([field.DeclaringType, field.FieldType]);
                break;
            case MethodBase method:
                Add([method.DeclaringType, .. method.GetParameters().Select(parameter => parameter.ParameterType)]);
                if (method is MethodInfo { ReturnType: var result } called)
                {
                    Add([result]);
                    if (called.IsGenericMethod)
                    {
                        Add([.. called.GetGenericArguments(), .. called.GetGenericArguments().SelectMany(ConstraintsOf)]);
                        GenericCalls.Add(called);
                    }
                }

                break;
        }
    }

    private void Add(Type?[] types)
    {
        foreach (var type in types)
        {
            if (type is not null && Types.Add(type))
            {
                Add([type.GetElementType(), type.DeclaringType, .. type.GetGenericArguments()]);
            }
        }
    }

    private static Type[] ConstraintsOf(Type argument) => argument.IsGenericParameter ? argument.GetGenericParameterConstraints() : [];
}
