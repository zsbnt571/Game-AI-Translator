// Legacy protocol 130/149 catalogue and controller reader. No script import or game execution.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Compiler;
EnsureDataLoaded();

string output=Environment.GetEnvironmentVariable("FUSION_GM_BUILD");
var original=Data.Code.Where(c=>c.ParentEntry==null&&!c.Name.Content.StartsWith("gml_GlobalScript_fusion130_")&&!c.Name.Content.StartsWith("gml_Object_obj_fusion130_")).ToArray();
var literals=original.SelectMany(c=>c.Instructions).Where(i=>i.Type1==UndertaleInstruction.DataType.String&&i.ValueString!=null).Select(i=>i.ValueString.Resource.Content).Distinct(StringComparer.Ordinal).Where(s=>s.Length>=2&&s.Length<=6000&&!s.Contains('\0')&&Regex.IsMatch(s,@"\p{L}")&&!Regex.IsMatch(s,@"^(?:[a-z]+://|[\w./\\-]+\.(?:png|jpg|ogg|wav|json|ini|yy|gml))$",RegexOptions.IgnoreCase)&&!Regex.IsMatch(s,@"^[a-z0-9_./\\]+$" )).Take(100000).ToArray();


// Read-only proof of an old derived resource after a game update.
// Compare the controller, not the game's own code, string IDs or save name.
var controllers=Data.Code.Where(c=>c.ParentEntry==null&&(c.Name.Content=="gml_GlobalScript_fusion130_bridge"||c.Name.Content.StartsWith("gml_Object_obj_fusion130_bridge_",StringComparison.Ordinal))).ToArray();
string Symbol(string name)=>name==null?null:Regex.Replace(name,@"___struct___\d+_","___struct___#_");
var body=controllers.Select(c=>new {name=c.Name.Content,ops=c.Instructions.Select(i=>new {
    i.Kind,i.Type1,i.Type2,i.ComparisonKind,i.TypeInst,i.JumpOffset,i.ArgumentsCount,i.Extra,
    call=Symbol(i.ValueFunction?.Name.Content),value=i.ValueString?.Resource.Content,variable=Symbol(i.ValueVariable?.Name.Content),
    number=i.ValueFunction==null&&i.ValueString==null&&i.ValueVariable==null?i.ValueLong:0
}).ToArray()}).ToArray();
File.WriteAllText(Path.Combine(output,"controller.json"),JsonConvert.SerializeObject(body));
File.WriteAllText(Path.Combine(output,"catalog.json"),JsonConvert.SerializeObject(new {texts=literals,files=1,partial=true}));
