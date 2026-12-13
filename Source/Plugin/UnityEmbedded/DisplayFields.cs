using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Fusion.Display
{
    // Consumes the host's field exports only. An absent, conflicting or
    // inflected rule leaves the ordinary lookup and whole-line fallback intact.
    internal sealed class DisplayFields
    {
        sealed class Row
        {
            public string Owner;
            public IList Parts, Slots, Target;
            public bool Authored, Inflected;
        }
        readonly Dictionary<string,List<Row>> rows = new Dictionary<string,List<Row>>(StringComparer.Ordinal);
        IDictionary words;
        static readonly Regex Numeric = new Regex(@"\A[-+]?[0-9]{1,12}(?:\.[0-9]{1,6})?\z", RegexOptions.CultureInvariant);
        static readonly Regex Compound = new Regex(@"[0-9][.-][0-9]+[.-][0-9]|[0-9]{1,4}/[0-9]{1,2}/[0-9]|[0-9]{1,2}:[0-9]{2}",RegexOptions.CultureInvariant);
        public void Clear() { rows.Clear(); words = null; }
        public void Configure(IDictionary request)
        {
            var data=request["fieldFormats"] as IList;
            if(data==null)return;
            Clear();
            if(data.Count>2048)return;
            words=request["fieldWords"] as IDictionary;
            foreach(object entry in data)
            {
                var obj=entry as IDictionary;
                if(obj==null)continue;
                var row=new Row { Owner=obj["Owner"] as string, Parts=obj["Parts"] as IList, Slots=obj["Slots"] as IList,
                    Target=obj["Target"] as IList, Authored=Equals(obj["Authored"],true), Inflected=obj["Category"] is string };
                if(row.Parts==null||row.Slots==null||row.Target==null||row.Slots.Count<1||row.Slots.Count>6||
                    row.Parts.Count!=row.Slots.Count+1||row.Target.Count!=row.Slots.Count*2+1)continue;
                bool valid=true;
                foreach(object part in row.Parts)valid&=part is string;
                foreach(object slot in row.Slots)valid&=slot is string;
                for(int i=0;i<row.Target.Count;i++)
                {
                    object piece=row.Target[i];
                    if(i%2==0)valid&=piece is string;
                    else if(piece is int || piece is double)
                    {
                        double index=Convert.ToDouble(piece);
                        valid&=index>=0&&index<row.Slots.Count&&Math.Floor(index)==index;
                    }
                    else valid=false;
                }
                if(!valid)continue;
                string first=(string)row.Parts[0], key=first.Substring(0,Math.Min(first.Length,3));
                List<Row> group;
                if(!rows.TryGetValue(key,out group))rows[key]=group=new List<Row>();
                group.Add(row);
            }
        }
        public bool TryRender(string source,Func<string,string> read,out string text)
        {
            text=null;
            if(rows.Count==0||string.IsNullOrEmpty(source)||source.Length>480||Compound.IsMatch(source))return false;
            int rank=-1;
            for(int size=0;size<=Math.Min(source.Length,3);size++)
            {
                List<Row> group;
                if(!rows.TryGetValue(source.Substring(0,size),out group))continue;
                foreach(var rule in group)
                {
                    int priority=rule.Authored?1:0;
                    string first=(string)rule.Parts[0];
                    if(priority<rank||source==rule.Owner||!source.StartsWith(first,StringComparison.Ordinal))continue;
                    int at=first.Length;
                    var values=new string[rule.Slots.Count];
                    int used=0;
                    for(int i=0;i<values.Length;i++)
                    {
                        string end=(string)rule.Parts[i+1];
                        int stop=i==values.Length-1?source.Length-end.Length:source.IndexOf(end,at,StringComparison.Ordinal);
                        if(stop<=at||stop-at>128||string.CompareOrdinal(source,stop,end,0,end.Length)!=0)break;
                        string value=source.Substring(at,stop-at);
                        if(!Numeric.IsMatch(value))
                        {
                            if((string)rule.Slots[i]=="%d"||value.IndexOfAny(new[]{'\n','[',']','{','}','<','>'})>=0)break;
                            string word=read(value)??(words==null?null:words[value] as string);
                            if(string.IsNullOrEmpty(word)||word==value)break;
                            value=word;
                        }
                        values[used++]=value; at=stop+end.Length;
                    }
                    if(used!=values.Length||at!=source.Length)continue;
                    if(rule.Inflected){text=null;return false;}
                    var result=new StringBuilder();
                    int last=-1,count=0;
                    foreach(object piece in rule.Target)
                    {
                        if(piece is string)
                        {
                            if(((string)piece).Length>0)last=-1;
                            result.Append((string)piece);
                        }
                        else
                        {
                            last=Convert.ToInt32(piece);
                            if(last==used-1)count++;
                            result.Append(values[last]);
                        }
                    }
                    // A growing final number must remain a prefix at every step.
                    if((string)rule.Parts[used]==""&&(last!=used-1||count!=1)){text=null;return false;}
                    string next=result.ToString();
                    if(priority==rank&&text!=next){text=null;return false;}
                    text=next;rank=priority;
                }
            }
            return rank>=0;
        }
    }
}
