using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static partial class UnityManagedDisplayCatalog
{
    // Inspector defaults, engineering overlays and sample components may use
    // real labels. They are not reliable sources of player-facing dialogue.
    private static bool TechnicalOwner(TypeDefinition type)
    {
        int depth=0;
        for(TypeDefinition? current=type;current!=null;current=current.DeclaringType)
        {
            if(++depth>64)return true;
            if(current.Namespace is "TMPro.Examples" or "UnityEngine.UI.Tests"
                ||current.Namespace.StartsWith("UnityEditor.",StringComparison.Ordinal)
                ||current.Namespace=="UnityEditor"||current.Name.EndsWith("Debugger",StringComparison.Ordinal)
                ||current.Name is "DebugConsole" or "DebugOverlay" or "DebugPanel"
                ||current.Name.EndsWith("Manifest",StringComparison.Ordinal))return true;
        }
        return false;
    }
    private static readonly Regex StoredIdentifier=new(
        @"^(?:[a-zA-Z][A-Za-z0-9]*(?:_[A-Za-z0-9]+){2,}|[a-zA-Z][A-Za-z0-9]*_[0-9]+|[a-zA-Z]:[\\/].*|[A-Za-z0-9_\-]+(?:[\\/][A-Za-z0-9_.\-]+){2,}|[0-9]{1,2}:[0-9]{2}\s*(?:AM|PM))$",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static bool StoredControl(TypeDefinition owner)
        =>owner.BaseType?.FullName is "UnityEngine.MonoBehaviour" or "UnityEngine.ScriptableObject"
          or "UnityEngine.EventSystems.UIBehaviour" or "UnityEngine.UI.Selectable";

    // Some interfaces keep dialogue or descriptions on the model until a later
    // refresh. Track the identity of a local field, never its spelling. This
    // supplies candidates for the catalogue only, never a write into the model.
    private static void ReadStored(List<Body> bodies,AssemblyDefinition assembly,Limits limits,
        string file,string hash,Action check,Action<EmbeddedCatalogSource> publish)
    {
        var fields=new Dictionary<FieldDefinition,Wrapper>();
        var escaped=new HashSet<FieldDefinition>();
        foreach(var body in bodies)
        {
            check();
            var code=body.Instructions;
            for(int i=0;i<code.Length;i++)
            {
                if((i&511)==0)check();
                var read=code[i];
                if(read.Operand is not FieldDefinition field||field.Module!=assembly.MainModule||field.IsStatic
                    ||field.DeclaringType.HasGenericParameters||field.FieldType.FullName!="System.String")continue;
                if(read.OpCode.Code==Code.Ldflda){escaped.Add(field);continue;}
                if(read.OpCode.Code!=Code.Ldfld||i+1>=code.Length||fields.ContainsKey(field)
                    ||!Call(code[i+1],out var call)||call.Parameters.Count!=1||!DisplaySetter(call)
                    ||TechnicalOwner(field.DeclaringType)||TechnicalOwner(body.Method.DeclaringType)
                    ||UnityTextResourceLanguageSelection.IsIdentifier(field.Name))continue;
                fields.Add(field,new([field.FullName,body.Method.FullName,call.FullName]));
            }
        }
        foreach(var field in escaped)fields.Remove(field);
        if(fields.Count==0)return;

        var relays=new Dictionary<MethodDefinition,Wrapper>();
        Wrapper? Target(Instruction instruction)
        {
            if(instruction.OpCode.Code==Code.Stfld&&instruction.Operand is FieldDefinition field)
                return fields.GetValueOrDefault(field);
            if(instruction.OpCode.Code is Code.Call or Code.Callvirt&&instruction.Operand is MethodDefinition method)
                return relays.GetValueOrDefault(method);
            return null;
        }
        // Final argument, unchanged and immediately consumed. Restrict forwarding
        // to non-dispatching methods and grow the graph exactly one hop at a time.
        for(int depth=0;depth<limits.WrapperDepth;depth++)
        {
            var next=new Dictionary<MethodDefinition,Wrapper>();
            foreach(var body in bodies)
            {
                check();
                var method=body.Method;
                if(relays.ContainsKey(method)||method.Parameters.Count==0||method.Parameters[^1].ParameterType.FullName!="System.String"
                    ||method.HasGenericParameters||method.DeclaringType.HasGenericParameters
                    ||(method.IsVirtual&&!method.IsFinal&&!method.DeclaringType.IsSealed)||TechnicalOwner(method.DeclaringType))continue;
                var code=body.Instructions;
                if(code.Any(item=>item.OpCode.Code is Code.Starg or Code.Starg_S or Code.Ldarga or Code.Ldarga_S
                    &&item.Operand is ParameterDefinition p&&p.Index==method.Parameters.Count-1))continue;
                for(int i=1;i<code.Length;i++)
                {
                    if((i&511)==0)check();
                    if(ForwardedParameter(code[i-1],method)!=method.Parameters.Count-1||Target(code[i]) is not { } target)continue;
                    next.Add(method,new([method.FullName,..target.Path]));break;
                }
            }
            if(next.Count==0)break;
            foreach(var item in next)relays.Add(item.Key,item.Value);
        }

        string id=assembly.MainModule.Mvid.ToString("D");
        foreach(var body in bodies)
        {
            check();var code=body.Instructions;
            if(TechnicalOwner(body.Method.DeclaringType))continue;
            bool inspector=body.Method.IsConstructor&&!body.Method.IsStatic&&StoredControl(body.Method.DeclaringType);
            for(int i=0;i+1<code.Length;i++)
            {
                if((i&511)==0)check();
                var item=code[i];
                if(inspector)
                {
                    if(item.OpCode.Code==Code.Call&&item.Operand is MethodReference {Name:".ctor"} ctor
                        &&ctor.DeclaringType.FullName==body.Method.DeclaringType.BaseType.FullName)inspector=false;
                    continue;
                }
                if(item.OpCode.Code!=Code.Ldstr||item.Operand is not string text||Target(code[i+1]) is not { } target
                    ||!UnityEmbeddedCatalog.IsDisplayText(text)||!UnityLocaleFiles.Display(text)||StoredIdentifier.IsMatch(text.Trim()))continue;
                publish(new(text,"managed-display-field-literal",file,hash,id,body.Method.MetadataToken.ToInt32(),
                    item.Offset,target.Path[^1],[body.Method.FullName,..target.Path]));
            }
        }
    }
}
