using Mono.Cecil;

namespace ScreenshotTranslationUiTester;

internal sealed partial class UnityV9Catalog
{
    // Metadata only. Resolve definitions within the same local module, without
    // loading, instantiating or following assembly references from a game.
    private readonly Dictionary<string,ModuleDefinition?> modules=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<TypeDefinition,FieldDefinition[]> shapes=new();
    public void Dispose(){foreach(var module in modules.Values)module?.Dispose();}
    private ModuleDefinition Open(string name)
    {
        if(modules.TryGetValue(name,out var m))return m??throw new NotSupportedException();
        if(modules.Count>=24)throw new NotSupportedException();
        modules[name]=null;
        string folder=Path.Combine(root,"Managed"),path=Path.Combine(folder,name);
        if(!SafeName(name,".dll")||!File.Exists(path)||new FileInfo(path).Length>32*1024*1024||
            ((File.GetAttributes(folder)|File.GetAttributes(path))&FileAttributes.ReparsePoint)!=0)throw new NotSupportedException();
        return modules[name]=ModuleDefinition.ReadModule(path,new ReaderParameters{ReadingMode=ReadingMode.Deferred,ReadSymbols=false});
    }
    private static bool EngineObject(string type)=>type is "UnityEngine.MonoBehaviour" or "UnityEngine.Behaviour" or
        "UnityEngine.Component" or "UnityEngine.ScriptableObject" or "UnityEngine.Object";
    private static bool Pointer(TypeDefinition def)
    {
        for(int i=0;i<24&&def.BaseType is {} t;i++)
        {
            if(EngineObject(t.FullName))return true;
            if(t.FullName is "System.Object" or "System.ValueType" or "System.Enum")return false;
            if(t.Scope!=def.Module)throw new NotSupportedException();
            def=def.Module.GetType(t.FullName)??throw new NotSupportedException();
        }
        throw new NotSupportedException();
    }
    private FieldDefinition[] Shape(TypeDefinition def)
    {
        if(shapes.TryGetValue(def,out var cached))return cached;
        var list=new Stack<TypeDefinition>();
        for(var current=def;;)
        {
            if(list.Count>=24||current.HasGenericParameters)throw new NotSupportedException();
            list.Push(current);
            var parent=current.BaseType;
            if(parent is null||EngineObject(parent.FullName)||parent.FullName is "System.Object" or "System.ValueType")break;
            if(parent.Scope!=current.Module)throw new NotSupportedException();
            current=current.Module.GetType(parent.FullName)??throw new NotSupportedException();
        }
        var fields=new List<FieldDefinition>();
        foreach(var current in list)
        foreach(var f in current.Fields)
        {
            if(f.IsStatic||f.IsLiteral||f.IsNotSerialized||f.IsInitOnly||
               !f.IsPublic&&!f.CustomAttributes.Any(a=>a.AttributeType.FullName=="UnityEngine.SerializeField"))continue;
            if(fields.Count>=1024)throw new NotSupportedException();
            fields.Add(f);
        }
        return shapes[def]=fields.ToArray();
    }

    private List<(string Path,string Text)> Decode(Script script,Cursor r)
    {
        ModuleDefinition module=Open(script.Assembly);
        var rootType=module.GetType(script.FullName)??throw new NotSupportedException();
        if(!Pointer(rootType))throw new NotSupportedException();
        var rows=new List<(string,string)>();
        int work=0;
        void Fields(TypeDefinition type,string parent,int depth)
        {
            if(depth>32)throw new NotSupportedException();
            foreach(var f in Shape(type))
            {
                string path=parent+"/"+f.Name;
                if(path.Length>2048)throw new NotSupportedException();
                Value(f.FieldType,path,f.Name,depth+1);
            }
        }
        void Value(TypeReference type,string path,string key,int depth,bool element=false)
        {
            if((++work&255)==0)token.ThrowIfCancellationRequested();
            if(work>250000||depth>32||rows.Count>16384)throw new NotSupportedException();
            switch(type.MetadataType)
            {
                case MetadataType.String:
                    string value=r.Text(1024*1024);
                    if(UnityEmbeddedCatalog.LegacyDisplayField(key,value))
                        foreach(string part in SerializedDialogueText.VisibleParts(value))
                            if(UnityEmbeddedCatalog.IsDisplayText(part))rows.Add((path,part));
                    return;
                case MetadataType.Boolean:
                    if(r.Bytes(1)[0]>1)throw new InvalidDataException();if(!element)r.Align();return;
                case MetadataType.Byte:case MetadataType.SByte:r.Skip(1);if(!element)r.Align();return;
                case MetadataType.Int16:case MetadataType.UInt16:case MetadataType.Char:r.Skip(2);if(!element)r.Align();return;
                case MetadataType.Single:case MetadataType.Int32:case MetadataType.UInt32:r.Skip(4);return;
                case MetadataType.Int64:case MetadataType.UInt64:case MetadataType.Double:r.Skip(8);return;
            }
            TypeReference? item=type switch{
                ArrayType {Rank:1} array=>array.ElementType,
                GenericInstanceType g when g.ElementType.FullName=="System.Collections.Generic.List`1"&&g.GenericArguments.Count==1=>g.GenericArguments[0],
                _=>null};
            if(item is not null)
            {
                if(element)throw new NotSupportedException();
                int count=r.Count(Math.Min(r.Left,65536));
                for(int i=0;i<count;i++)Value(item,path+"["+i.ToString(System.Globalization.CultureInfo.InvariantCulture)+"]",key,depth+1,true);
                r.Align();return;
            }
            switch(type.FullName)
            {
                case "UnityEngine.Vector2":r.Skip(8);return;
                case "UnityEngine.Vector3":r.Skip(12);return;
                case "UnityEngine.Color":case "UnityEngine.Vector4":case "UnityEngine.Quaternion":case "UnityEngine.Rect":r.Skip(16);return;
                case "UnityEngine.Color32":case "UnityEngine.TextAnchor":case "UnityEngine.LayerMask":r.Skip(4);return;
                case "UnityEngine.GameObject":case "UnityEngine.Transform":case "UnityEngine.Texture":case "UnityEngine.Texture2D":
                case "UnityEngine.AudioClip":case "UnityEngine.Material":case "UnityEngine.Mesh":case "UnityEngine.AnimationClip":
                case "UnityEngine.Sprite":case "UnityEngine.Font":r.Skip(8);return;
            }
            if(type.Scope!=module)throw new NotSupportedException();
            var def=module.GetType(type.FullName)??throw new NotSupportedException();
            if(def.IsEnum){r.Skip(4);return;}
            if(Pointer(def)){r.Skip(8);return;}
            if(!def.IsSerializable||def.IsAbstract)throw new NotSupportedException();
            Fields(def,path,depth);r.Align();
        }
        Fields(rootType,"",0);
        if(r.Left!=0)throw new InvalidDataException();
        return rows;
    }
}
