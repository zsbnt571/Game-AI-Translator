global using System.IO;
using System.Reflection;
namespace HarmonyLib
{
    public class Harmony
    {
        public Harmony(string id){}
        public void Patch(MethodBase method,HarmonyMethod prefix=null,HarmonyMethod postfix=null,HarmonyMethod transpiler=null,HarmonyMethod finalizer=null){}
        public void Unpatch(MethodBase method,MethodInfo patch){}
        public void UnpatchSelf(){}
    }
    public class HarmonyMethod { public HarmonyMethod(MethodInfo method){} }
    public class CodeInstruction
    {
        public System.Reflection.Emit.OpCode opcode;
        public object operand;
        public List<object> labels=new(),blocks=new();
        public CodeInstruction(CodeInstruction item){opcode=item.opcode;operand=item.operand;labels=new(item.labels);blocks=new(item.blocks);}
    }
}
namespace UnityEngine
{
    public class Object { static int sequence;readonly int id=++sequence;public bool destroyed;public int GetInstanceID()=>id;public static implicit operator bool(Object o)=>o!=null&&!o.destroyed; }
    public class Font:Object {public bool HasCharacter(char c)=>!char.IsSurrogate(c);public static Font CreateDynamicFontFromOSFont(string[] fonts,int size)=>new();}
    public class Component:Object { public T GetComponentInParent<T>() where T:class=>null; }
    public class Resources { public static T[] FindObjectsOfTypeAll<T>()=>Array.Empty<T>(); }
}
namespace UnityEngine.UI {public class Text:UnityEngine.Component {public string text {get;set;}public UnityEngine.Font font{get;set;}=new();}public class InputField:UnityEngine.Component{} }
