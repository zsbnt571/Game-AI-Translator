/* Local presentation of formats supplied by Fusion during this epoch. */
function createFusionFieldFormats(read) {
    "use strict";
    var buckets=new Map(), words=Object.create(null), names=Object.create(null), panels=Object.create(null), cardinals=new Map();
    var number=/^[-+]?\d+(?:\.\d+)?$/, name;
    try{name=new RegExp("^[\\p{L}\\p{M}]+(?:[ '’-][\\p{L}\\p{M}]+){1,3}$","u");}catch(ignore){}
    function configure(q,epoch) {
        if(q.op==="translationPrepare"||q.op==="translationDisable"){buckets.clear();names=words=panels=Object.create(null);return;}
        if((q.op!=="translationEnable"&&q.op!=="translationPoll")||(q.epoch!=null&&q.epoch!==epoch)||!Array.isArray(q.fieldFormats))return;
        buckets.clear();words=Object.assign(Object.create(null),q.fieldWords);names=Object.assign(Object.create(null),q.fieldNames);panels=Object.assign(Object.create(null),q.fieldPanels);
        q.fieldFormats.slice(0,2048).forEach(function(row){
            if(!row||!Array.isArray(row.Parts)||!Array.isArray(row.Slots)||!Array.isArray(row.Target)||!row.Slots.length||row.Slots.length>6||row.Parts.length!==row.Slots.length+1)return;
            var k=row.Parts[0].slice(0,3);if(!buckets.has(k))buckets.set(k,[]);buckets.get(k).push(row);
        });
    }
    function slotText(s){return read(s)||words[s];}
    function scalar(s) {
        var result,priority=-1;
        if(s.length>480)return;
        for(var n=0;n<=Math.min(s.length,3);n++){
            var rows=buckets.get(s.slice(0,n))||[];
            for(var i=0;i<rows.length;i++){
                var r=rows[i],p=r.Authored?1:0;
                if(p<priority||r.Owner===s||s.indexOf(r.Parts[0])!==0)continue;
                var at=r.Parts[0].length,values=[],categories=[];
                for(var j=0;j<r.Slots.length;j++){
                    var d=r.Parts[j+1],end=j+1===r.Slots.length?s.length-d.length:s.indexOf(d,at);
                    if(end<=at||end-at>128||s.slice(end,end+d.length)!==d)break;
                    var v=s.slice(at,end);
                    if(number.test(v)){categories.push(Number(v));}else{
                        if(r.Slots[j]==="%d")break;
                        var t=slotText(v);if(!t||t===v)break;v=t;
                    }
                    values.push(v);at=end+d.length;
                }
                if(at!==s.length||values.length!==r.Slots.length)continue;
                if(r.Category){try{
                    if(!cardinals.has(r.Locale))cardinals.set(r.Locale,new Intl.PluralRules(r.Locale));
                    if(":"+categories.map(function(x){return cardinals.get(r.Locale).select(x);}).join(",")!==r.Category)continue;
                }catch(ignore){continue;}}
                var text=r.Target.map(function(v){return typeof v==="number"?values[v]:v;}).join("");
                if(priority===p&&result!==text)return;
                result=text;priority=p;
            }
        }
        return result;
    }
    function named(s){
        if(!name||s.length>64||s.indexOf(" ")<0||!name.test(s))return;
        var first=s.indexOf(" "),last=s.lastIndexOf(" "),answer;
        var sides=[["<"+s.slice(0,first+1),s.slice(first+1)],[">"+s.slice(last),s.slice(0,last)]];
        for(var i=0;i<sides.length;i++){var pair=sides[i],t=names[pair[0]],word=slotText(pair[1]);
            if(!t||!word)continue;var value=t[0]+word+t[1];if(answer!==undefined&&value!==answer)return;answer=value;}
        return answer;
    }
    function render(s){
        if(typeof s!=="string"||s.length>6000)return;
        var exact=read(s);if(panels[s]&&exact===panels[s][0])return panels[s][1];
        if(exact!==undefined&&exact!==null)return exact;
        function one(line){
            var known=slotText(line);if(known)return known;
            var formatted=scalar(line)||named(line);if(formatted)return formatted;
            var edge=/^(\s*(?:\(\d+\)|\d+[.)])\s+)(.+)$/.exec(line);
            if(edge){var label=slotText(edge[2])||scalar(edge[2])||named(edge[2]);if(label)return edge[1]+label;}
        }
        if(s.indexOf("\n")<0)return one(s);
        var lines=s.split(/(\r?\n)/);if(lines.length>63)return;
        var changed=false;
        for(var i=0;i<lines.length;i+=2){
            if(!lines[i].trim())continue;
            var value=one(lines[i]);if(!value)return;changed=changed||value!==lines[i];lines[i]=value;
        }
        return changed?lines.join(""):undefined;
    }
    return {configure:configure,render:render};
}
