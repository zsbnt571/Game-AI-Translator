/* Fusion RPG MV/MZ text cache and display hooks. Game data and saves stay original. */
function createFusionRpgTranslation(g) {
    "use strict";
    // Older MV players have Map/Set but no Array.from or Array.prototype.find.
    // Keep the fallback local and count a UTF-16 surrogate pair as one code point.
    function glyphArray(value){
        if(typeof Array.from==="function")return Array.from(value);
        return value.match(/[\uD800-\uDBFF][\uDC00-\uDFFF]|[\s\S]/g)||[];
    }
    function collectionKeys(collection){
        var keys=[];
        collection.forEach(function(value,key){keys.push(key);});
        return keys;
    }
    var startupId="",reconciling=false,allowLive=true,rawExact=Object.create(null),exactVariants=Object.create(null);
    var displayObservations=new Set(),reportedDisplays=new Set();
    // Some plugins draw a growing string on another bitmap, outside updateMessage.
    // Compare to the current authored page before consulting any translation table.
    var blockedPaths=Object.create(null),seenSamples=Object.create(null),openingPages=[],sourcePaths=Object.create(null);
    function blockFragment(path,value){
        var row=blockedPaths[path]||(blockedPaths[path]={n:0,s:[]});row.n++;
        if((seenSamples[path]||0)<5){
            var chars=glyphArray(value);row.s.push({length:chars.length,start:chars.slice(0,20).join("")});
            seenSamples[path]=(seenSamples[path]||0)+1;
        }
    }
    var pageEvents=[],pageSerial=0,lastStandard=null,aheadTickets=new WeakMap(),selectedTicket=0;
    function evidence(kind,page,source,extra){
        if(!page||!source||source.length>6000||pageEvents.length>=512)return;
        // The provider receives the message key, while the message window
        // retains the plugin's layout tags. Match the same identity for time
        // and hit statistics without changing the actual draw buffer.
        if(page.message){
            source=key(source);
            if(!source.trim())return;
        }
        if(!page.evidenceId)page.evidenceId=++pageSerial;
        var row={kind:kind,id:page.evidenceId,text:source,at:Date.now()};
        if(extra)Object.assign(row,extra);
        pageEvents.push(row);
    }
    function finishedPage(page,source,ready){
        if(!page||!source||page.evidenceFinish===source)return;
        // A popup may be rebuilt from an already translated drawing. It
        // never enters the provider queue and cannot be waiting for a reply.
        if(!ready&&(outputs[source]||outputs[key(source)]||keepOriginal[key(source)]))return;
        page.evidenceFinish=source;
        evidence("finish",page,source,{ready:!!ready,catalog:!!page.matched,seen:page.evidenceStart||page.changedAt||Date.now()});
    }
    function paintedPage(page,source){
        if(!page||!source||page.evidencePaint===source)return;
        page.evidencePaint=source;evidence("paint",page,source);
    }
    function takeRevealReport(){
        var report={blocks:blockedPaths,pages:openingPages,customPaint:paintTotals,pageEvents:pageEvents.splice(0)};blockedPaths=Object.create(null);openingPages=[];return report;
    }
    var choiceSource=null;
    function revealingFragment(value,path){
        // MZ builds a choice list before clearing the prior message state.
        // An exact option can itself be the prefix of a line in that message.
        if(value===choiceSource&&choiceSource!==null)return false;
        var message=activeMessage(),state=message&&message._textState;
        if(!state||typeof value!=="string"||!value||typeof state.text!=="string")return false;
        var page=message._fusionOriginal;
        if(!page||value===page||value===state.text)return false;
        if(state._fusionFragmentPage!==page){
            state._fusionFragmentPage=page;
            state._fusionAuthoredLines=key(page).split("\n").concat(key(state.text).split("\n"));
        }
        var partial=state._fusionAuthoredLines.some(function(line){return value.length<line.length&&line.indexOf(value)===0;});
        if(partial)blockFragment(path,value);return partial;
    }
    function currencyGlyph(value){
        return typeof value==="string"&&value.length===1&&value.toUpperCase()!==value.toLowerCase()&&
            g.$dataSystem&&g.$dataSystem.currencyUnit===value;
    }
    function recordDisplay(source){
        if(currencyGlyph(source))return;
        if(revealingFragment(source,"rpg.recordDisplay"))return;
        if(typeof source!=="string"||source.length<1||source.length>6000||reportedDisplays.has(source)||displayObservations.size>=256)return;
        displayObservations.add(source);
    }
    function takeDisplayObservations(){
        var seen=collectionKeys(displayObservations);displayObservations.clear();
        if(reportedDisplays.size>50000)reportedDisplays.clear();
        seen.forEach(function(s){reportedDisplays.add(s);});return seen;
    }
    function rememberExact(source,target){
        var normalized=key(source);
        exactStartup[source]=target;
        if(startupId){
            if(normalized!==source&&!Object.prototype.hasOwnProperty.call(rawExact,source))
                (exactVariants[normalized]||(exactVariants[normalized]=[])).push(source);
            rawExact[source]=target;
        }
        if(normalized!==source&&exactStartup[normalized]===undefined)exactStartup[normalized]=key(target);
    }
    function forgetExact(source){
        var normalized=key(source);
        delete rawExact[source];delete exactStartup[source];
        var variants=exactVariants[normalized];
        if(variants){
            variants=variants.filter(function(v){return v!==source;});
            if(variants.length)exactVariants[normalized]=variants;else delete exactVariants[normalized];
        }
        if(rawExact[normalized]!==undefined)exactStartup[normalized]=rawExact[normalized];
        else if(variants&&variants.length)exactStartup[normalized]=key(rawExact[variants[0]]);
        else delete exactStartup[normalized];
    }
    var enabled=false,cache=Object.create(null),outputs=Object.create(null),pending=Object.create(null),retry=Object.create(null),queue=[],windows=[],hooks=[],epoch=0,hookRevision=0,hookOwner={};
    var drawings=[],drawingBytes=0,replaying=false,rawAllText=null,displayDepth=0,localizedPlainOwner=null;
    var splitMessages=Object.create(null),keepOriginal=Object.create(null);
    var creatingMessageContents=0;
    var messagePage=null,messageCanvas=null,messageDrawScope=null,messageIconScope=null,messageReplaying=false;
    var messageFontResult={messageRedrawPending:false,messageRedrawn:false};
    var characters=typeof createFusionCharacterRuntime==='function'?createFusionCharacterRuntime(function(){refresh(true);}):null;
    var characterFacts=Object.create(null);
    function speakerActor(raw){
        if(typeof raw!=='string'||!raw||raw.length>200)return null;
        raw=raw.replace(/\x1b/g,'\\');
        var match=/^\\N\[([1-9][0-9]{0,7})\]$/i.exec(raw),actor=null,id=0;
        if(match){id=Number(match[1]);actor=g.$gameActors&&g.$gameActors.actor(id);}
        else {
            // Only an explicit speaker field is matched. Do not scan dialogue,
            // compare names fuzzily, infer a face or choose the first duplicate.
            if(/[\\<>\r\n]/.test(raw)||!Array.isArray(g.$dataActors)||g.$dataActors.length>10000)return null;
            for(var n=1;n<g.$dataActors.length;n++){
                var data=g.$dataActors[n];if(!data||data.id!==n)continue;
                var live=g.$gameActors&&g.$gameActors._data&&g.$gameActors._data[n];
                var name=live&&typeof live.name==='function'?live.name():data.name;
                if(raw!==data.name&&raw!==name)continue;
                if(id&&id!==n)return null;id=n;
            }
            if(id)actor=g.$gameActors&&g.$gameActors.actor(id);
        }
        return actor&&typeof actor.actorId==='function'&&actor.actorId()===id?actor:null;
    }
    function authoredNameBox(source){
        // YEP Message Core's documented name-window protocol. Require its
        // actual runtime contract; a similar string in ordinary text is data.
        if(!(g.Imported&&g.Imported.YEP_MessageCore)||!g.Window_Message||typeof g.Window_Message.prototype.convertNameBox!=='function')return null;
        var escaped=String(source).replace(/\x1b/g,'\\').replace(/\\\\/g,'\x00'),rows=[],re=/\\N(?:T|D)?(?:C|R|[1-5])?<([^<>\r\n]{1,200})>/gi,m;
        while((m=re.exec(escaped)))rows.push(m);
        return rows.length===1?{name:rows[0][1],token:rows[0][0]}:null;
    }
    function messageRuns(source){
        if(typeof source!=='string')return null;
        var box=authoredNameBox(source),body=box?source.replace(box.token,''):source;
        var wrapped=!!(g.Imported&&g.Imported.YEP_MessageCore&&/<wordwrap>/i.test(body));
        if(g.Imported&&g.Imported.YEP_MessageCore){
            // The game's WordWrap conversion folds physical lines before applying its explicit breaks.
            // Parse only the formatting tokens. Running the full game converter here can replay effects.
            if(wrapped){
                var wrapSpace=g.Yanfly&&g.Yanfly.Param&&g.Yanfly.Param.MSGWrapSpace;
                body=body.replace(/<wordwrap>/gi,'').replace(/[\n\r]+/g,wrapSpace?' ':'');
            }
            body=body.replace(/<(?:br|line break)>/gi,wrapped?'\n':'');
        }
        // These directives change layout before painting. Keep the actual
        // contents dimensions and captured typeface instead of executing them.
        var controls="",centered=false;
        body=body.replace(/^(?:(?:\\FI\b|\\MSG(?:WIDTH|ROWS)\[\d{1,5}\]|<CENTER>)[ \t]*)+/i,function(prefix){
            controls=prefix.trim().toUpperCase();centered=controls.indexOf("<CENTER>")>=0;return "";
        });
        if(centered)body=body.replace(/<\/CENTER>$/i,"");
        if(/\\(?:[VNP]\[\d+\]|G\b)/i.test(body))body=expand(body);
        body=body.replace(/\\[.!|><^]/g,"");
        var fragments=body.split(/(\\C\[\d{1,3}\]|\\I\[\d{1,6}\])/ig),color=0,runs=[],colored=false;
        for(var i=0;i<fragments.length;i++){
            if(i%2){
                var number=Number(fragments[i].slice(3,-1));
                if(fragments[i][1].toUpperCase()==='I')runs.push({icon:number,text:''});
                else {color=number;colored=true;}
                continue;
            }
            if(/[\\<>\x00-\x09\x0b-\x1f]/.test(fragments[i]))return null;
            if(fragments[i])runs.push({text:fragments[i],color:color});
        }
        return {runs:runs,wrapped:wrapped,colored:colored,controls:controls,centered:centered};
    }
    function paintColor(message,index){
        if(g.ColorManager&&typeof g.ColorManager.textColor==='function')return g.ColorManager.textColor(index);
        if(typeof message.textColor==='function')return message.textColor(index);
        return null;
    }
    function localizationWrapper(value){
        return typeof value==="string"&&value.indexOf("[")>=0&&/[\\\x1b]([a-z][a-z0-9_]*)\[[^\]\r\n]+\][\s\S]*?[\\\x1b]\1END\b/i.test(value);
    }
    function displayBoundary(value){return key(value).replace(/(?:\\n|\n)+$/g,"");}
    function stripLegacy(value,keepEscapes){
        return value.replace(/[\\\x1b]([a-z][a-z0-9_]*)\[([^\]\r\n]+)\]([\s\S]*?)[\\\x1b]\1END\b/gi,function(_,code,id,body){return keepEscapes?body:body.replace("\\n","\n");});
    }
    var localizedIds=Object.create(null),localizedShells=Object.create(null),localizedManual=Object.create(null);
    function localizedKey(source,body){
        var ids=[],m,pattern=/[\\\x1b]([a-z][a-z0-9_]*)\[([^\]\r\n]+)\][\s\S]*?[\\\x1b]\1END\b/gi;
        while((m=pattern.exec(source)))ids.push([m[1],m[2]]);
        return JSON.stringify([ids,displayBoundary(body)]);
    }
    function rememberLocalized(source,value){
        if(!localizationWrapper(source)||!localizationWrapper(value))return;
        [false,true].forEach(function(rawFallback){
            var body=stripLegacy(source,rawFallback),lookup=localizedKey(source,body),target=displayBoundary(stripLegacy(value,rawFallback));
            if(!compatible(displayBoundary(body),target))return;
            if(localizedIds[lookup]===undefined)localizedIds[lookup]=target;
            else if(localizedIds[lookup]!==target)localizedIds[lookup]=null;
        });
    }
    function finalLocalized(original){return function(raw){
        var displayed=original.apply(this,arguments);
        if(!enabled||!localizationWrapper(raw)||typeof displayed!=="string"||localizationWrapper(displayed)||outputs[displayed])return displayed;
        var selected=key(displayed),found,old=cache[raw]||cache[key(raw)]||localizedShells[raw]||localizedShells[key(raw)];
        // Use this exact id's paid translation only while its original default
        // matches the plugin's selected, fully rendered source.
        if(localizedManual[displayBoundary(selected)]!==undefined)found=localizedManual[displayBoundary(selected)];
        var fallback=displayBoundary(expand(stripLegacy(raw,true)))===displayBoundary(selected);
        if(found===undefined&&old&&localizationWrapper(old)&&(fallback||displayBoundary(expand(stripLegacy(raw)))===displayBoundary(selected))){
            var candidate=displayBoundary(expand(stripLegacy(old,fallback)));
            if(compatible(displayBoundary(selected),candidate))found=candidate;
        }
        if(found===undefined)found=localizedIds[localizedKey(raw,selected)]||undefined;
        if(found===undefined)found=translated(selected);
        if(found===undefined)found=translated(displayBoundary(selected));
        if(g.Window_Message&&this instanceof g.Window_Message){
            if(!this._fusionLocalizedPage||this._fusionLocalizedPage.raw!==raw||this._fusionLocalizedPage.source!==selected)
                this._fusionLocalizedPage={raw:raw,source:selected};
            this._fusionLocalizedPage.target=found;
            this._fusionShownText=found===undefined?selected:found;
            if(messagePage&&messagePage.owner===this)messagePage.painted=this._fusionShownText;
        }
        if(found===undefined){text(displayBoundary(selected),this,true);return displayed;}
        // The engine already parsed the source. Deliver equivalent escape
        // tokens to its painter without invoking the third-party converter again.
        return displayed.indexOf("\x1b")>=0?found.replace(/\\/g,"\x1b"):found;
    };}
    function displayedPageText(message,raw){
        var page=message._fusionLocalizedPage;
        if(!page||page.raw!==raw)return enabled?messageText(raw):tableText(raw);
        if(!enabled)return page.source;
        var value=translated(displayBoundary(page.source));
        return value===undefined?(page.target===undefined?page.source:page.target):value;
    }
    // Display-table plugins resolve numbered tokens late, sometimes only
    // inside Bitmap.drawText. Ask the active, public text resolver first.
    // Never queue the table key or rewrite the game's data/command list.
    function tableToken(source){
        return typeof source==="string"&&/[\\\x1b]I18N\[\d+\]/i.test(source);
    }
    function tableText(source){
        if(!tableToken(source)||!g.TextManager||typeof g.TextManager.translate!=="function")return source;
        try{
            var value=g.TextManager.translate(source.replace(/\x1bI18N\[/gi,"\\I18N["));
            return typeof value==="string"&&value.length<=6000&&value.trim()&&!tableToken(value)?value:source;
        }catch(_){return source;}
    }
    function messageText(source){
        if(!enabled)return source;
        if(tableToken(source))source=tableText(source);
        if(localizationWrapper(source)||tableToken(source))return source;
        if(!characters)return text(source,null,true);
        var message=g.$gameMessage,raw=message&&typeof message.speakerName==='function'?message.speakerName():null;
        var box=raw===null?authoredNameBox(source):null;
        var actor=speakerActor(box?box.name:raw);
        var identity=null;
        if(actor){
            var kind=g.Utils&&g.Utils.RPGMAKER_NAME==='MV'?'mv':raw!==null?'mz':'mv';
            var id=kind+':actor:'+actor.actorId(),facts=characterFacts[id]||[];
            identity={id:id,name:typeof actor.name==='function'?actor.name():id,evidence:facts.slice(-3)};
            if(source&&facts[facts.length-1]!==source){facts=facts.concat([source]).slice(-3);if(Object.keys(characterFacts).length<256||characterFacts[id])characterFacts[id]=facts;}
        }
        return characters.render('message',source,identity,function(){return translated(source);},function(){return text(source,null,true);});
    }
    var customFont=typeof createFusionGameFontPolicy==='function'?createFusionGameFontPolicy(g,g.__fusionGameFontOptions,function(){if(enabled||fontIndependent()){install();refresh(true,null,true);}}):null;
    function fontIndependent(){return customFont&&customFont.independent&&customFont.independent();}
    function storedPairsHash(entries){
        // Identifies accepted pairs, not pixels or resource writes. Old browser
        // contexts without Node retain their count-only receipt contract.
        if(typeof fusionSourcePairsHash==="function")return fusionSourcePairsHash(entries);
        if(typeof require!=="function")return null;
        var crypto=require("crypto"),Bytes=require("buffer").Buffer,hash=crypto.createHash("sha256");
        function frame(length){var bytes=Bytes.alloc?Bytes.alloc(4):new Bytes(4);bytes.writeUInt32LE(length,0);hash.update(bytes);}
        var pairs=entries.slice().sort(function(a,b){return a.source<b.source?-1:a.source>b.source?1:0;});frame(pairs.length);
        pairs.forEach(function(pair){[pair.source,pair.text].forEach(function(text){var bytes=Bytes.from?Bytes.from(text,"utf8"):new Bytes(text,"utf8");frame(bytes.length);hash.update(bytes);});});
        return hash.digest("hex");
    }
    // YEP adds these layout markers at runtime; keep other tags and escape codes exact.
    function key(value){return String(value).replace(/\r\n/g,"\n").replace(/\x1b/g,"\\").replace(/<WordWrap>/gi,"");}
    var templates=Object.create(null),templateBuckets=Object.create(null);
    function registerTemplate(source,translation){
        if(!Object.prototype.hasOwnProperty.call(templates,source)){
            var marker=source.search(/\\[VNP]\[\d+\]|\\G\b/i),prefix=source.slice(0,Math.min(3,Math.max(0,marker)));
            (templateBuckets[prefix]||(templateBuckets[prefix]=[])).push(source);
        }
        templates[source]=translation;
    }
    function expand(value){
        // The engine may expand variables and actor names before custom windows draw.
        // Resolve source and translated template against the same current game state.
        // Match stock MV/MZ's two bounded variable passes and escaped literal
        // backslashes. A literal \\V marker must never read a game variable.
        var escaped=value.replace(/\\/g,"\x1b").replace(/\x1b\x1b/g,"\x00");
        for(var pass=0;pass<2;pass++)escaped=escaped.replace(/\x1bV\[(\d+)\]/gi,function(code,id){
            try{var v=g.$gameVariables&&g.$gameVariables.value(Number(id));return v==null?code:String(v);}catch(_){return code;}
        });
        return escaped.replace(/\x1b([NP])\[(\d+)\]/gi,function(code,kind,id){
            id=Number(id);kind=kind.toUpperCase();
            try{
                var actor=kind==="N"&&g.$gameActors?g.$gameActors.actor(id):kind==="P"&&g.$gameParty?g.$gameParty.members()[id-1]:null;
                return actor&&actor.name?String(actor.name()):code;
            }catch(_){return code;}
        }).replace(/\x1bG/gi,function(code){return g.TextManager&&g.TextManager.currencyUnit||code;})
          .replace(/\x1b/g,"\\").replace(/\x00/g,"\\\\");
    }
    function templateTranslation(value){
        var result;
        var candidates=[];for(var length=0;length<=Math.min(3,value.length);length++){var bucket=templateBuckets[value.slice(0,length)];if(bucket)candidates=candidates.concat(bucket);}
        candidates.some(function(source){
            if(expand(source)!==value)return false;
            var candidate=expand(templates[source]);
            if(result!==undefined&&result!==candidate){result=null;return true;}
            result=candidate;return false;
        });
        return result===null?undefined:result;
    }
    function lineNeedsLookup(line){
        // Name/control-only lines belong to the engine, including actor substitution.
        var body=line.replace(/\\(?:N(?:T|D)?(?:C|R|[1-5])?<[^<>\r\n]+>|[A-Z]+\[[^\]\r\n]*\])/gi,"").replace(/<[^<>\r\n]+>/g,"");
        return valid(body);
    }
    var exactStartup=Object.create(null),lookupIndex=null;
    function knownLabel(value){
        if(!value||value.length>80)return false;
        var actors=g.$dataActors;
        if(actors&&actors.some(function(actor){return actor&&actor.name===value;}))return true;
        var terms=g.$dataSystem&&g.$dataSystem.terms;
        if(terms&&[terms.commands,terms.basic,terms.params].some(function(labels){return Array.isArray(labels)&&labels.indexOf(value)>=0;}))return true;
        var message=g.$gameMessage;
        return !!(message&&Array.isArray(message._choices)&&message._choices.indexOf(value)>=0);
    }
    function independent(a,b){
        if(a.length>80||b.length>180)return false;
        var title=/^[A-Z][A-Za-z’\x27-]*(?: [A-Z][A-Za-z’\x27-]*){0,3} (?:and|or|of|per|for|to|in|at|with) [A-Z][A-Za-z’\x27-]*(?: [A-Z][A-Za-z’\x27-]*){0,3}$/;
        if(title.test(a)&&(/^[A-Z][A-Za-z’\x27-]+(?: (?:[A-Z][A-Za-z’\x27-]+|and|or|of|per|for|to|in|at|with)){1,6}$/.test(b)||/^[A-Z][a-z]+(?: [a-z]+){0,3} to [a-z]+\b/.test(b)))return true;
        var parallel=/^(To|From|For|With|Without) [A-Z][A-Za-z’\x27 -]+$/,m=parallel.exec(a);
        if(m&&b.indexOf(m[1]+" ")===0&&parallel.test(b))return true;
        if(/^[A-Z]{2,}(?: [A-Z]{2,}){1,6}$/.test(a)&&/^[A-Z][a-z]/.test(b)&&/[.!?][\x22\x27”’)]*$/.test(b))return true;
        return /^(?:it|he|she|we|they|you|i)(?:[\x27’](?:s|re|m|ve)| (?:is|are|was|were|have|has|will|can))\b/i.test(a)&&/^[a-z][a-z\x27’ -]{0,35} (?:doesn[\x27’]t|don[\x27’]t|didn[\x27’]t|isn[\x27’]t|aren[\x27’]t|cannot|can[\x27’]t) [a-z]/i.test(b);
    }
    function hardBreak(left,right){
        left=left.trim();right=right.trim();
        var marker=/^(?:【[^】]+】|[^\\\r\n:：]{1,70}[:：]|(?:\\[A-Za-z]+(?:\[[^\]]*\]|<[^>]*>)?|<[^>]+>|\s)+)$/i;
        var item=/^(?:[•●◆]\s*|[-*]\s+|\d+[.)、]\s*)\S/;
        return !left||!right||independent(left,right)||knownLabel(left)||knownLabel(right)||/[.!?。！？؟।॥…][\x22\x27”’»」』】）)\]]*$/.test(left)||marker.test(left)||marker.test(right)||item.test(left)||item.test(right);
    }
    function fold(left,right){
        return left+(/\s$/.test(left)||/^\s/.test(right)||/[\u3040-\u30ff\u3400-\u9fff]$/.test(left)&&/^[\u3040-\u30ff\u3400-\u9fff]/.test(right)?"":" ")+right;
    }
    function paragraphs(value){
        var lines=key(value).split("\n"),parts=[lines[0]];
        for(var i=1;i<lines.length;i++){
            if(hardBreak(lines[i-1],lines[i]))parts.push(lines[i]);
            else parts[parts.length-1]=fold(parts[parts.length-1],lines[i]);
        }
        return parts;
    }
    var fields=typeof createFusionFieldFormats==="function"?createFusionFieldFormats(exact):null;
    function exact(source){return cache[source]===undefined?exactStartup[source]:cache[source];}
    function translated(value){
        if(revealingFragment(value,"rpg.translated"))return undefined;
        var stored=storedTranslation(value);
        if(typeof value!=="string"||value.indexOf("\n")<0)return stored;
        var parts=value.split(/(\r\n|[\r\n])/);
        if(!parts.some(function(s,i){return !(i%2)&&keepOriginal[key(s)];}))return stored;
        if(stored!==undefined){
            var shown=stored.split(/(\r\n|[\r\n])/);
            if(shown.length===parts.length){
                for(var i=0;i<parts.length;i+=2)if(keepOriginal[key(parts[i])])shown[i]=parts[i];
                return shown.join("");
            }
            return parts.map(function(s,i){if(i%2||keepOriginal[key(s)])return s;var t=storedTranslation(s);return t===undefined?s:t;}).join("");
        }
        return stored;
    }
    function storedTranslation(value){
        if(keepOriginal[key(value)])return value;
        if(Object.prototype.hasOwnProperty.call(cache,value))return cache[value];
        if(Object.prototype.hasOwnProperty.call(exactStartup,value))return exactStartup[value];
        var normalized=key(value),result=exact(normalized);
        if(result===undefined && fields)result=fields.render(normalized);
        if(result===undefined)result=templateTranslation(normalized);
        if(result===undefined&&normalized.indexOf("\n")>=0){
            var lines=paragraphs(normalized),all=true;
            result=lines.map(function(line){if(!lineNeedsLookup(line)||keepOriginal[line])return line;var found=exact(line);if(found===undefined)found=templateTranslation(line);if(found!==undefined)return found;all=false;return line;}).join("\n");
            if(!all)result=undefined;
        }
        if(result!==undefined&&/<WordWrap>/i.test(value)&&!/<WordWrap>/i.test(result))result="<WordWrap>"+result;
        return result;
    }
    var unicodeLetters=null;try{unicodeLetters=new RegExp("\\p{L}","u");}catch(_){/* Older NW.js uses the conservative fallback below. */}
    function valid(value){return typeof value==="string"&&value.length>=1&&value.length<=6000&&value.indexOf("\x00")<0&&(unicodeLetters?unicodeLetters.test(value):value.toLowerCase()!==value.toUpperCase()||/[\u3040-\u30ff\u4e00-\u9fff\uac00-\ud7af\u0620-\u064a\u066e-\u06d3\u0750-\u077f\u08a0-\u08c9\u0e01-\u0e2e\u0e30-\u0e3a\u0e40-\u0e46\u0e4d]/.test(value));}
    function compatible(source,translation){
        if(typeof translation!=="string"||!translation.trim()||translation.length>12000||translation.indexOf("\x00")>=0||translation.indexOf("⟦RPG")>=0)return false;
        function codes(value){return key(value).match(/<\/?[A-Za-z][^>\r\n]{0,160}>|\\(?:(?:RESETSHAKE|SHAKE|WAVE|SLIDE|CIRCLE)(?:<[^>\r\n]{0,160}>)?|[A-Za-z]+(?:\[[^\]\r\n]*\])?|[.!|><^{}$\\])/gi)||[];}
        var a=codes(source),b=codes(translation),aa=a.slice().sort(),bb=b.slice().sort();
        if(aa.length!==bb.length||aa.some(function(v,i){return v!==bb[i];}))return false;
        function control(v){return !/^\\[VN]\[\d+\]$/i.test(v);}
        a=a.filter(control);b=b.filter(control);return a.every(function(v,i){return v===b[i];});
    }
    function labelParts(name){
        return /^([^\\<>\[\]*+\r\n]{1,80}?)([ \t]*(?:\+[ \t]*)?\*[ \t]*)$/.exec(name);
    }
    function labelValue(name){
        var parts=labelParts(name),base=parts?parts[1]:name,dedicated=translated(name);
        if(base.length>48||/[.!?。！？]/.test(base)||base.trim().split(/\s+/).length>4)return dedicated;
        var translation=dedicated===undefined&&parts?translated(base):dedicated;
        if(typeof translation!=="string")return undefined;
        var annotated=labelParts(translation);
        return (annotated?annotated[1]:translation)+(parts?parts[2]:"");
    }
    function choiceLabel(source){
        var label=tableText(source);
        return typeof label==="string"&&/\\(?:[VNP]\[\d+\]|G\b)/i.test(label)?expand(label):label;
    }
    function choiceSet(options){
        if(!Array.isArray(options)||options.length<2||options.length>64||
            !options.every(function(s){return typeof s==="string"&&s.length<=600;}))return null;
        var resolved=options.map(choiceLabel);
        return resolved.every(function(s){return s.length<=600&&!tableToken(s);})?resolved:null;
    }
    var choiceDisplay=null,choiceWindow=null,drawnChoices=null;
    function choiceIdentity(){
        var m=g.$gameMessage;
        return m?JSON.stringify([m._texts,m._choices]):"";
    }
    // A menu or a startup page can temporarily contain a source-to-source
    // entry. Such a row is a cache hit, so it never enters _fusionTexts.
    // A later contextual reply must still invalidate this displayed group.
    function changedChoices(changed){
        var group=drawnChoices;
        if(!group||!changed||group.window!==choiceWindow||choiceWindow._destroyed||
           group.message!==g.$gameMessage||group.identity!==choiceIdentity())return null;
        return group.labels.some(function(label){return changed[key(label)];})?group.window:null;
    }
    function updateChoiceDisplay(group,payload){
        var values=Object.create(null),signature="";
        if(group&&payload&&payload.question===group.question&&
           JSON.stringify(payload.options)===JSON.stringify(group.options)&&Array.isArray(payload.entries)){
            payload.entries.slice(0,64).forEach(function(e){
                if(e&&group.options.indexOf(e.source)>=0&&valid(e.source)&&typeof e.text==="string"&&
                    e.text.length<=12000&&compatible(e.source,e.text))values[e.source]=e.text;
            });
            if(Object.keys(values).length)signature=JSON.stringify([choiceIdentity(),group.question,group.options,values]);
        }
        if(signature===(choiceDisplay?choiceDisplay.signature:""))return;
        choiceDisplay=signature?{signature:signature,owner:g.$gameMessage,identity:choiceIdentity(),values:values}:null;
        if(choiceWindow&&choiceWindow.visible&&typeof choiceWindow.refresh==="function"&&!choiceWindow._destroyed){
            try{choiceWindow.refresh();}catch(_){}
        }
    }
    function observeChoice(label,owner,displayed){
        var previous=choiceSource;choiceSource=label;
        try{
            if(!valid(label)||keepOriginal[key(label)]||!lineNeedsLookup(label))return label;
            if(displayed)recordDisplay(label);
            if(choiceDisplay&&choiceDisplay.owner===g.$gameMessage&&choiceDisplay.identity===choiceIdentity()&&
                choiceDisplay.values[label]!==undefined)return choiceDisplay.values[label];
            var found=translated(label);
            if(found!==undefined)return found;
            if(outputs[label]||localizationWrapper(label))return label;
            text(label,owner,true,"rpg.choice");
        }finally{choiceSource=previous;}
    }
    // Keep the contextual table separate from cache, pending and exactStartup.
    // A dialogue choice may use the same spelling as a command on the title screen.
    var menuLabels=Object.create(null),menuSeen=Object.create(null),menuHits=[];
    function replaceMenuLabels(q){
        menuLabels=Object.create(null);menuSeen=Object.create(null);menuHits=[];
        var rows=q.menuLabels;
        if(!rows||typeof rows!=="object")return;
        Object.keys(rows).slice(0,96).forEach(function(k){
            if(k&&k.length<=48&&typeof rows[k]==="string"&&rows[k].length>0&&rows[k].length<=64)
                menuLabels[k]=rows[k];
        });
    }
    function menuWindow(owner){
        return !!(owner&&!(g.Window_ChoiceList&&owner instanceof g.Window_ChoiceList)&&
            (g.Window_TitleCommand&&owner instanceof g.Window_TitleCommand||
            g.Window_MenuCommand&&owner instanceof g.Window_MenuCommand||
            g.Window_GameEnd&&owner instanceof g.Window_GameEnd||
            g.Window_Options&&owner instanceof g.Window_Options||
            g.Scene_Options&&g.SceneManager&&g.SceneManager._scene instanceof g.Scene_Options&&
            g.Window_Selectable&&owner instanceof g.Window_Selectable));
    }
    // A formatted caption is one display label. Never strip variables,
    // assignment codes, dialogue text or codes embedded in the middle.
    function formattedMenu(name,owner,drawing){
        if(name.length>128||!/[\\\x1b]/.test(name)||/[\r\n]/.test(name))return;
        var parts=/^((?:[ \t]*[\\\x1b](?:I|C)\[\d{1,5}\]){1,6}[ \t]*)([^\\\x1b\[\]<>\r\n]+?)((?:[ \t]*[\\\x1b]C\[\d{1,5}\])?[ \t]*)$/i.exec(name);
        if(!parts||!parts[2].trim())return;
        if(!drawing||keepOriginal[key(name)]||keepOriginal[key(parts[2])])return name;
        var stored=exact(name);
        if(stored===undefined)stored=exact(key(name));
        if(stored!==undefined)return stored;
        var local=controlLabel(parts[2],true);
        var caption=local!==undefined?local:text(parts[2],owner,true);
        return parts[1]+caption+parts[3];
    }
    function controlLabel(name,drawing){
        if(name.length>128||/[\r\n]/.test(name)||keepOriginal[key(name)])return;
        var label=name.trim(),value=menuLabels[label.toLowerCase()];
        if(!value){
            // Numbered sound variants share the chosen pack's SFX caption.
            // The number is game state and stays verbatim; complete edits win.
            var sample=/^(Cursor|Confirm|Cancel|Buzzer)([ \t]+\d{1,3})$/i.exec(label);
            if(!sample||exact(name)!==undefined||exact(key(name))!==undefined)return;
            var base=sample[1].toLowerCase()+" sfx";
            if(!menuLabels[base])return;
            value=menuLabels[base]+sample[2];
        }
        if(!drawing)return name; // commandName can be used as an action key
        if(!menuSeen[name]&&Object.keys(menuSeen).length<96){menuSeen[name]=true;menuHits.push(name);}
        return name.replace(label,value);
    }
    // Custom options renderers can take a command name straight to a
    // rich-text sprite. Restrict translation to the item's drawing pass.
    var renderingItem=null;
    function withMenuItem(original){return function(){
        if(!enabled||!menuWindow(this))return original.apply(this,arguments);
        var previous=renderingItem;renderingItem=this;
        try{return original.apply(this,arguments);}finally{renderingItem=previous;}
    };}
    var commandOutputs = new WeakMap();
    function commandLabel(name,owner,priority){
        if(!enabled||typeof name!=="string")return name;
        if(priority&&owner&&commandOutputs.get(owner)===name)return name;
        if(owner&&!priority)commandOutputs.delete(owner);
        if(g.Window_ChoiceList&&owner instanceof g.Window_ChoiceList){
            choiceWindow=owner;
            var options=choiceSet(g.$gameMessage&&g.$gameMessage._choices),caption=choiceLabel(name);
            if(options&&options.indexOf(caption)>=0){
                drawnChoices={window:owner,message:g.$gameMessage,identity:choiceIdentity(),labels:options};
                // Resolve the entire group before drawing any translated item.
                // The missing siblings are observed by the same window, so its
                // normal refresh replaces the group on the final reply.
                var ready=true,result=caption;
                options.forEach(function(label){
                    var value=observeChoice(label,owner,label===caption);
                    if(value===undefined)ready=false;
                    else if(label===caption)result=value;
                });
                if(!ready)result=caption;
                if(!priority)commandOutputs.set(owner,result);
                return result;
            }
        }
        name=tableText(name);
        if(tableToken(name))return name;
        if(menuWindow(owner)){
            var formatted=formattedMenu(name,owner,priority);
            if(formatted!==undefined)return formatted;
            var local=controlLabel(name,priority);
            if(local!==undefined)return local;
        }
        var display=labelValue(name);if(display!==undefined)return display;
        var parts=labelParts(name);if(parts){text(parts[1],owner,priority);return name;}
        var choice=g.Window_ChoiceList && owner instanceof g.Window_ChoiceList;
        var composed=!choice && typeof fusionMenuParts==="function" && fusionMenuParts(name,exact);
        if(composed){
            if(!composed.complete)text(name,owner,priority);
            if(owner && !priority)commandOutputs.set(owner,composed.value);
            return composed.value;
        }
        return text(name,owner,priority);
    }
    function text(value,owner,priority,path) {
        if(enabled&&tableToken(value))value=tableText(value);
        if(tableToken(value)||revealingFragment(value,"rpg.text"))return value;
        if(!enabled||!valid(value)||localizationWrapper(value)||/^(?:Loading\s+)?(?:img|audio|movies|data|js)[\/\\].+\.(?:png|jpg|jpeg|webp|ogg|m4a|wav|webm|mp4|json|js)(?:\?\S*)?$/i.test(value.trim()))return value;
        if(characters&&characters.isOutput(value))return value;
        var found=translated(value);if(found!==undefined)return found;
        if(currencyGlyph(value))return value;
        if(outputs[value])return value;
        var originalValue=value;value=key(value);
        // A message may contain only a variable marker. Capture its current
        // display value, not the marker or the script that assigned it. Reads
        // use the same bounded V/N/P/G expansion as cached templates; neither
        // the message data nor the underlying game variables are overwritten.
        if(value.indexOf("\n")>=0){
            var lines=paragraphs(value);
            // Keep the page in its source language until all editable lines resolve.
            // capture() reuses the normal host permission, deduplication and retry path.
            // With no known lines, retain the host's whole-message lookup and context.
            if(splitMessages[value]||(lines.length>1&&lines.some(knownLabel))||lines.some(function(line){return lineNeedsLookup(line)&&translated(line)!==undefined;})){
                lines.forEach(function(line){if(lineNeedsLookup(line)&&translated(line)===undefined)text(line,owner,priority);});
                return originalValue;
            }
        }
        var expanded=expand(value);
        if(expanded!==value){
            value=expanded;
            found=translated(value);if(found!==undefined)return /<WordWrap>/i.test(originalValue)&&!/<WordWrap>/i.test(found)?"<WordWrap>"+found:found;
            if(!valid(value)||outputs[value])return originalValue;
        }
        if(owner){owner._fusionTexts=owner._fusionTexts||Object.create(null);owner._fusionTexts[value]=true;}
        if(Object.prototype.hasOwnProperty.call(cache,value))return cache[value];
        if(owner&&windows.indexOf(owner)<0&&windows.length<100)windows.push(owner);
        if(allowLive&&!pending[value]&&(!retry[value]||retry[value]<Date.now())&&Object.keys(pending).length<256){pending[value]=true;sourcePaths[value]=path||"rpg.text";if(priority)queue.unshift(value);else queue.push(value);}
        return originalValue;
    }
    // Only look through straight-line Show Text commands in the active interpreter.
    // Branches, transfers, calls and plugin commands can select different dialogue.
    var messageAhead=[], commandAheadPending=false, openingMessage=null;
    function hasEventMessages(){
        return !!(g.Game_Interpreter&&typeof g.Game_Interpreter.prototype.command101==="function"&&
            g.Game_Message&&typeof g.Game_Message.prototype.allText==="function"&&
            g.Window_Message&&typeof g.Window_Message.prototype.updateLoading==="function");
    }
    function visualStep(code){
        // Animation, balloon, fades, tint, flash, shake, weather, music
        // storage / replay and backdrop changes stay on this interpreter.
        // 205 (move route) can run scripts, and 285 writes a variable.
        return [212,213,221,222,223,224,225,236,243,244,281,282,283,284].indexOf(code)>=0;
    }
    function eventMessages(interpreter,previewAt){
        var preview=typeof previewAt==="number";
        var afterVisual=false;
        var list=interpreter._list,pos=preview?previewAt:interpreter._index,first=list&&list[pos],pages=[];
        if(!first||first.code!==101)return pages;
        var end=Math.min(list.length,pos+64);
        while(pos<end&&pages.length<6){
            var commandIndex=pos,item=list[pos++];
            if(!item||item.indent!==first.indent)break;
            if(item.code!==101){
                // The options themselves are visible on this route. Stop at the
                // choice. Neither branch code nor a future variable value is known.
                if(item.code===102&&item.parameters&&Array.isArray(item.parameters[0])){
                    var options=item.parameters[0];
                    if(options.length>=2&&options.length<=12)options.forEach(function(label){
                        if(pages.length>=12||typeof label!=="string"||label.length>600||
                            /[\\\x1b<>{}\[\]%$]/.test(label)||tableToken(label)||localizationWrapper(label))return;
                        if(valid(label)&&pages.indexOf(label)<0)pages.push(label);
                    });
                    break;
                }
                // Comments, waits, sound and picture changes leave the event on this path.
                if([108,408,230,231,232,233,234,235,241,242,245,246,249,250,251].indexOf(item.code)>=0)continue;
                if(visualStep(item.code)){afterVisual=true;continue;}
                break;
            }
            var lines=[];
            while(pos<end&&list[pos]&&list[pos].code===401&&list[pos].indent===first.indent){
                var line=list[pos++].parameters;
                if(!line||typeof line[0]!=="string")return pages;
                lines.push(line[0]);
            }
            if(pos===end&&list[pos]&&list[pos].code===401)break;
            var source=key(lines.join("\n"));
            // In a wait or fade we don't know what variable, table, plugin
            // or actor data will be in effect when a future page is shown.
            if((preview||afterVisual)&&(/[\\\x1b](?![.!|<>^{}]|[cCiI]\[\d+\])|[<>{}\[\]%$]/.test(source.replace(/\\[cCiI]\[\d+\]/g,""))||
                tableToken(source)||localizationWrapper(source)))break;
            if(valid(source)&&!localizationWrapper(source)&&pages.indexOf(source)<0){
                pages.push(source);
                var tickets=aheadTickets.get(interpreter);
                if(!tickets||tickets.list!==list){tickets={list:list,byIndex:new Map()};aheadTickets.set(interpreter,tickets);}
                if(!preview&&commandIndex===interpreter._index){
                    selectedTicket=tickets.byIndex.get(commandIndex)||0;tickets.byIndex.delete(commandIndex);
                }else if(!tickets.byIndex.has(commandIndex)){
                    var ticket=++pageSerial;tickets.byIndex.set(commandIndex,ticket);
                    evidence("ahead",{evidenceId:ticket},source,{ticket:ticket});
                }
            }
        }
        return pages;
    }
    // The main map interpreter may spend a second fading in or showing a
    // picture before command101. Read only the short, deterministic prefix
    // of that live list. Never execute an event, inspect an unchosen branch,
    // delay input, or alter the game's index or wait counter.
    function upcomingWhileIdle(){
        var scene=g.SceneManager&&g.SceneManager._scene,ip=g.$gameMap&&g.$gameMap._interpreter;
        // A common event already running is the active path. Only consult
        // its leaf, never a suspended parent or a potential future call.
        for(var depth=0;ip&&ip._childInterpreter;depth++){
            if(depth>=8||!(ip._childInterpreter instanceof g.Game_Interpreter))return [];
            ip=ip._childInterpreter;
        }
        if(!scene||!scene._messageWindow||!ip||!Array.isArray(ip._list)||
            (typeof g.Scene_Map==="function"&&!(scene instanceof g.Scene_Map))||typeof ip._index!=="number"||ip._index<0)return [];
        var list=ip._list,pos=ip._index,end=Math.min(list.length,pos+24);
        var indent=list[pos]&&list[pos].indent;
        while(pos<end){
            var item=list[pos];
            if(!item||item.indent!==indent)return [];
            if(item.code===101)return eventMessages(ip,pos);
            // Enter Loop falls through once. Repeat Above, Break Loop and
            // jumps never do. Do not cross a script or variable assignment.
            if(item.code===112)indent++;
            else if(!visualStep(item.code)&&[108,408,121,230,231,232,233,234,235,241,242,245,246,249,250,251].indexOf(item.code)<0)return [];
            pos++;
        }
        return [];
    }
    function beginEventMessage(original){
        return function(){
            if(enabled&&g.$gameMessage&&!g.$gameMessage.isBusy()){selectedTicket=0;messageAhead=eventMessages(this);commandAheadPending=true;}
            return original.apply(this,arguments);
        };
    }
    var openingHealthy=false,healthUntil=0,openingKeep="";
    function openingPolicy(q){
        openingKeep=typeof q.openingKeep==="string"?q.openingKeep:"";
        if(typeof q.openingHealthy==="boolean"){
            openingHealthy=q.openingHealthy;healthUntil=Date.now()+1200;
        }
    }
    function openingInput(win,page){
        var input=g.Input,touch=g.TouchInput;
        if((input&&input.isLongPressed&&input.isLongPressed("ok"))||
           (touch&&touch.isLongPressed&&touch.isLongPressed()))return "longPress";
        var skipping=[g.$gameSystem,g.$gameMessage,win,g.SceneManager&&g.SceneManager._scene].some(function(owner){
            return owner&&["isSkip","isSkipping","isSkipMode","isFastForward","_autoSkip","_skipMode","_isSkipping"].some(function(name){
                try{return owner[name]===true||typeof owner[name]==="function"&&owner[name]()===true;}catch(_){return false;}
            });
        });
        if(skipping)return "skipMode";
        var keys=["ok","cancel"];
        var trigger=0;
        if(input&&input.isTriggered){
            if(input.isTriggered("ok"))trigger|=1;
            if(input.isTriggered("cancel"))trigger|=2;
        }
        if(touch&&touch.isTriggered&&touch.isTriggered())trigger|=4;
        if(touch&&touch.isCancelled&&touch.isCancelled())trigger|=8;
        if(page.started==null){
            page.inherited=!!(win&&(win._showFast||win._lineShowFast)||trigger||
                input&&input.isPressed&&keys.some(function(k){return input.isPressed(k);})||touch&&touch.isPressed&&touch.isPressed());
        }else if(trigger&~page.triggered)return "newPress";
        page.triggered=trigger;
        return null;
    }
    var startingMessage=null;
    function skipping(win){
        var input=openingInput(win,{});
        return input==="longPress"||input==="skipMode";
    }
    function noteSwap(kind,elapsed){
        if(openingPages.length<512)openingPages.push({result:kind,ms:elapsed||0});
    }
    function waitingForReveal(message){
        var state=message._textState;
        // A plugin may retain the consumed state until the pause is dismissed.
        // Never reveal future text at an in-line pause or before the buffer flush.
        return !!state&&!(message.pause&&typeof state.text==="string"&&state.index===state.text.length&&!state.buffer);
    }
    function matchingMessagePaint(win,page,wanted){
        var log=messagePage,bitmap=win.contents;
        if(!log||log.owner!==win||log.presentation!==page||log.bitmap!==bitmap||log.blocked||
            log.width!==bitmap.width||log.height!==bitmap.height||log.ctx!==bitmap._context||!log.calls.length)return false;
        var run=messageRuns(wanted);
        if(!run||!run.runs.length||!matchingIcons(log,run))return false;
        var shown=log.calls.filter(function(c){
            return !c.wrapMeasurement&&c.args[2]>=0&&c.args[2]<bitmap.height&&c.args[1]<bitmap.width&&
                c.style.paintOpacity!==0;
        }).map(function(c){return c.args[0];}).join("");
        var expected=run.runs.map(function(part){return part.text;}).join("");
        var gap=run.wrapped?/\s/g:/[\r\n]/g;
        return !!shown.trim()&&shown.replace(gap,"")===expected.replace(gap,"");
    }
    // During a native \! pause the rest of the page is still secret. Use
    // only the already-painted prefix, without touching the engine cursor,
    // advancing the wait, or committing a finish/paint for the whole page.
    function restorePausePaint(log){
        var old=log&&log.pausePaint;
        if(!old)return;
        log.pausePaint=null;
        var bitmap=log.bitmap;
        if(log.blocked||log.owner.contents!==bitmap||log.ctx!==bitmap._context||bitmap.width!==log.width||bitmap.height!==log.height)return;
        if(!messageCanvas||messageCanvas.ctx!==log.ctx||messageCanvas.hooks.some(function(h){return log.ctx[h.name]!==h.wrapper;})){
            blockMessagePage(log);return;
        }
        var prior=messageReplaying;messageReplaying=true;
        try{
            log.ctx.putImageData(old.image,0,0);
            if(bitmap._setDirty)bitmap._setDirty();else if(bitmap._baseTexture&&bitmap._baseTexture.update)bitmap._baseTexture.update();
        }catch(_){blockMessagePage(log);}
        finally{messageReplaying=prior;}
    }
    function pausedDialogue(win,raw){
        var log=messagePage,state=win._textState;
        if(!log||log.owner!==win||log.presentation!==win._fusionPresentation||log.blocked||log.original||
            win._fusionLocalizedPage||log.painted!==raw||log.presentation.skip||!win.pause||!state||state.buffer||
            typeof state.text!=="string"||!(state.index>=2&&state.index<state.text.length)||
            state.text.slice(state.index-2,state.index)!=="\x1b!")return;
        var wanted=translated(raw);
        if(log.pausePaint){
            if(log.pausePaint.index===state.index&&log.pausePaint.wanted===wanted)return;
            restorePausePaint(log);
        }
        if(!wanted||wanted===raw)return;
        var source=key(raw),target=key(wanted),native=key(state.text);
        if(source.length>6000||target.length>12000||/[\\<>\x00-\x09\x0b-\x1f]/.test((source+target).replace(/\\!/g,"")))return;
        var prefix=key(state.text.slice(0,state.index-2));
        var segments=source.split("\\!"),translatedSegments=target.split("\\!"),count=prefix.split("\\!").length;
        if(count>=segments.length||segments.length!==translatedSegments.length||
           segments.concat(translatedSegments).some(function(t){return !t.trim();}))return;
        var wrapped=!!(g.Imported&&g.Imported.YEP_MessageCore&&/<wordwrap>/i.test(raw));
        function compare(t){return wrapped?t.replace(/\s/g,""):t;}
        var shown=segments.slice(0,count).join("\\!");
        if(compare(native)!==compare(source)||compare(prefix)!==compare(shown))return;
        var wrap=wrapped?"<WordWrap>":"",text=wrap+translatedSegments.slice(0,count).join("\\!");
        if(!matchingMessagePaint(win,log.presentation,wrap+shown))return;
        // The preview has its own drawing journal. Save the exact native
        // pixels so the next typewriter stroke can use its original metrics.
        var trial=Object.assign({},log,{painted:wrap+shown});
        messagePage=trial;
        try{
            if(repaintMessageText(win,text,true)&&trial.original){
                log.pausePaint={image:trial.original.image,index:state.index,wanted:wanted};
                if(trial.blocked)restorePausePaint(log);
            }
        }finally{messagePage=log;}
    }
    function finishDialogue(win){
        var page=win._fusionPresentation;
        if(!enabled||!page||page.swapped)return;
        var waiting=waitingForReveal(win);
        if((waiting&&!win.pause)||!g.$gameMessage||!rawAllText||!g.$gameMessage.isBusy())return;
        if(page.message!==g.$gameMessage||page.lines!==g.$gameMessage._texts||win!==activeMessage())return;
        var raw=rawAllText.call(g.$gameMessage);
        if(raw!==win._fusionOriginal)return;
        if(waiting){pausedDialogue(win,raw);return;}
        restorePausePaint(messagePage);
        var now=Date.now(),first=page.finished==null;
        if(first){page.finished=now;}
        var wanted=displayedPageText(win,raw);
        var evidenceSource=win._fusionLocalizedPage&&win._fusionLocalizedPage.raw===raw?win._fusionLocalizedPage.source:tableText(raw);
        var inspect=wanted!==evidenceSource&&evidenceSource.indexOf("\n")>=0;
        var originals=inspect?evidenceSource.split("\n"):null,rendered=inspect?wanted.split("\n"):null;
        var mixed=inspect&&originals.length===rendered.length&&originals.some(function(s,i){
            return s===rendered[i]&&valid(s)&&!keepOriginal[key(s)]&&!knownLabel(s)&&translated(s)===undefined;
        });
        finishedPage(page,evidenceSource,!mixed&&(wanted!==evidenceSource||page.cachedSkip));
        if(wanted===win._fusionShownText){
            // A cached translation follows the native typewriter path. No
            // redraw is needed. Verify this page's on-screen paint journal
            // instead of assuming that a cache hit means it was displayed.
            if(!mixed&&wanted!==evidenceSource&&page.evidencePaint!==evidenceSource&&matchingMessagePaint(win,page,wanted))
                paintedPage(page,evidenceSource);
            return;
        }
        if(!repaintMessageText(win,wanted))return;
        page.swapped=true;
        if(mixed)evidence("mixed",page,evidenceSource,{painted:originals.filter(function(s,i){return s!==rendered[i];})});
        else paintedPage(page,evidenceSource);
        noteSwap(first?"readyAtFinish":"late",now-page.finished);
    }
    function wrap(proto,name,make) {
        if(!proto||typeof proto[name]!=="function"||proto[name]._fusionHookOwner===hookOwner)return;
        var original=proto[name],replacement=make(original);replacement._fusionHookOwner=hookOwner;
        proto[name]=replacement;hookRevision++;
        // A late plugin can replace an entry. Keep one ownership record per slot.
        hooks=hooks.filter(function(h){return h.proto!==proto||h.name!==name;});
        hooks.push({proto:proto,name:name,original:original,replacement:replacement});
    }
    // Buffer plain bitmap lettering until the end of the current render pass.
    // Window_Message and formatted/control-code draws retain their native paths.
    var paintBatches=new Map(),activeBlocks=[],glyphRuns=new WeakMap(),windowLine=null;
    var growthEvidence=[],bitmapIds=new WeakMap(),bitmapSerial=0,paintGeneration=0,pendingSlots=Object.create(null);
    function noteSlot(source,slot){
        if(!pending[key(source)])return;
        if(!Object.prototype.hasOwnProperty.call(pendingSlots,source))pendingSlots[source]=slot;
        else if(pendingSlots[source]!==slot)pendingSlots[source]="";
    }
    var paintScheduled=false,blockBytes=0;
    function normalizedSource(s){return paragraphs(s).join("\n");}
    // Comparison drops ECMAScript whitespace on both sides. The source and target
    // retain their spelling, controls and spaces as cache and provider identities.
    function paintKey(value){return value.replace(/\s+/g,"");}
    var paintCode=/\\\\|[\\\x1b](?:[A-Za-z]+(?:\[[^\]\r\n]*\]|<[^>\r\n]*>)?|[.!|><^{}$])|<\/?[A-Za-z][^>\r\n]{0,160}>/gi;
    var invisiblePaint=/^(?:\\(?:C|I|FS|PX|PY|OC|OW)\[\d+\]|\\[.!|><^{}$]|<\/?(?:WordWrap|br)>|\\(?:RESETSHAKE|SHAKE|WAVE|SLIDE|CIRCLE)(?:<[^>]*>)?)$/i;
    var paintCatalogue=new Set(),paintCatalogueIndex=null,paintCatalogueReady=false,paintCatalogueExpected=false;
    var paintFallbacks=new Map(),paintFallbackRequests=[];
    var paintRevision=-1,paintOffset=0,paintResync=false,paintScope=null,paintConfirmed="";
    function resetPaintCatalog(){
        paintCatalogue.clear();paintCatalogueIndex=null;paintCatalogueReady=false;paintCatalogueExpected=false;paintFallbacks.clear();
        paintRevision=-1;paintOffset=0;paintResync=false;paintScope=null;paintConfirmed="";
    }
    function acceptPaintCatalog(batch){
        if(!batch||!Array.isArray(batch.sources))return;
        if(batch.offset===0&&batch.revision!==paintRevision){
            paintCatalogue.clear();paintScope=null;paintOffset=0;paintRevision=batch.revision;
        }
        if(paintOffset!==batch.offset||paintRevision!==batch.revision){paintResync=true;paintCatalogueReady=false;return;}
        paintScope=null;
        batch.sources.forEach(function(s){if(typeof s==="string"&&s.length<=6000)paintCatalogue.add(s);});
        paintOffset+=batch.sources.length;paintResync=false;paintCatalogueIndex=null;
        paintCatalogueReady=batch.complete===true;paintCatalogueExpected=true;
    }
    function paintParts(raw){
        var parts=[""],tokens=[],offset=0;
        raw.replace(paintCode,function(token,at){
            parts[parts.length-1]+=raw.slice(offset,at);offset=at+token.length;
            token=token.replace(/^\x1b/,"\\");
            if(token==="\\\\")parts[parts.length-1]+="\\";
            else if(!invisiblePaint.test(token)){tokens.push(token);parts.push("");}
            return token;
        });
        parts[parts.length-1]+=raw.slice(offset);return {parts:parts,tokens:tokens};
    }
    function paintBinding(token){
        if(!/^\\(?:[NPV]\[\d+\]|G)$/i.test(token))return null;
        var value=expand(token);
        return value===token?null:value;
    }
    function paintProjection(form){
        var chunks=[form.parts[0]],unknown=[];
        form.tokens.forEach(function(token,i){
            var value=paintBinding(token);
            if(value===null){unknown.push(token);chunks.push(form.parts[i+1]);}
            else chunks[chunks.length-1]+=value+form.parts[i+1];
        });
        return {parts:chunks.map(paintKey),tokens:unknown};
    }
    function putPaintKey(map,key,raw){
        if(!key)return;
        if(!map.has(key))map.set(key,raw);
        else if(map.get(key)!==raw)map.set(key,null);
    }
    function paintIndex(sources){
        var plain=new Map(),dynamic=[],bindings=new Map();
        sources.forEach(function(raw){
            if(typeof raw!=="string"||!raw.length)return;
            var form=paintParts(raw);
            if(form.tokens.length){
                dynamic.push({raw:raw,form:form});
                form.tokens.forEach(function(token){if(/^\\(?:[NPV]\[\d+\]|G)$/i.test(token))bindings.set(token,null);});
            }else putPaintKey(plain,paintKey(form.parts[0]),raw);
        });
        return {keys:collectionKeys(plain).sort(),plain:plain,dynamic:dynamic,bindings:bindings,tick:-1};
    }
    function refreshBindings(index){
        if(!index.dynamic.length)return;
        var frame=g.Graphics&&typeof g.Graphics.frameCount==="number"?g.Graphics.frameCount:paintTick;
        if(index.tick===frame&&index.bound)return;
        index.tick=frame;var changed=!index.bound;
        index.bindings.forEach(function(previous,token){
            var current=paintBinding(token);
            if(current!==previous){index.bindings.set(token,current);changed=true;}
        });
        if(!changed)return;
        var plain=new Map(),patterns=new Map(),leading=[];
        index.dynamic.forEach(function(entry){
            var pattern=paintProjection(entry.form);
            if(!pattern.tokens.length){putPaintKey(plain,pattern.parts[0],entry.raw);return;}
            var bucket=pattern.parts[0].charAt(0);
            if(bucket&&!patterns.has(bucket))patterns.set(bucket,[]);
            (bucket?patterns.get(bucket):leading).push({raw:entry.raw,pattern:pattern});
        });
        index.bound={plain:plain,keys:collectionKeys(plain).sort(),patterns:patterns,leading:leading};
    }
    // Unresolved fields need a literal anchor after the field. A trailing field
    // cannot establish completion. A still-possible candidate counts as a rival.
    function patternRelation(pattern,visible){
        var pieces=pattern.parts,first=pieces[0],n=visible.length;
        if(first.indexOf(visible)===0)return {complete:pieces.length===1&&first===visible,key:pieces.join(""),pending:!first};
        if(visible.indexOf(first)!==0||pieces.length===1)return null;
        var cursor=first.length,values=Object.create(null),ranges=Object.create(null),ends=0,ended=false;
        for(var i=1;i<pieces.length;i++){
            var literal=pieces[i];if(!literal)return {pending:true};
            var at=visible.indexOf(literal,cursor);
            if(at<0){
                // Until the following literal is visible, an arbitrary field
                // provides no evidence that would justify showing a translation.
                var rest=visible.slice(cursor);
                var anchored=!!first||i>1||rest.length>0&&literal.indexOf(rest)===0;
                return {pending:!anchored,complete:false,key:pieces.join(""),values:values};
            }
            if(visible.indexOf(literal,at+1)>=0)return {pending:true};
            values[pattern.tokens[i-1]]=visible.slice(cursor,at);ranges[pattern.tokens[i-1]]=[cursor,at];
            ends=at+literal.length;cursor=ends;ended=i===pieces.length-1;
        }
        if(ended&&ends<n)return null;
        return {complete:ended&&ends===n,key:visible,values:values,ranges:ranges,pending:!ended};
    }
    function visiblePaintTarget(raw,values){
        var t=translated(raw);
        if(typeof t!=="string")return undefined;
        return t.replace(paintCode,function(token){
            token=token.replace(/^\x1b/,"\\");
            if(token==="\\\\")return "\\";
            if(invisiblePaint.test(token))return "";
            var value=paintBinding(token);
            return value!==null?value:values&&values[token]!==undefined?values[token]:"";
        });
    }
    function findPaint(index,visible,preferComplete,physical){
        var result=null,count=0;
        function checkKeys(table){
            var keys=table.keys,lo=0,hi=keys.length;
            while(lo<hi){var m=(lo+hi)>>>1;if(keys[m]<visible)lo=m+1;else hi=m;}
            var k=keys[lo];if(!k||k.indexOf(visible)!==0)return;
            count+=table.plain.get(k)===null?2:1;
            if(keys[lo+1]&&keys[lo+1].indexOf(visible)===0){
                // A complete multi-row redraw can also be the prefix of a longer
                // reveal. Only show an exact answer shared by every continuation.
                if(!preferComplete||k!==visible||count!==1)count++;
                else{
                    var exactTarget=visiblePaintTarget(table.plain.get(k));
                    for(var i=lo+1;i<keys.length&&keys[i].indexOf(visible)===0;i++){
                        var raw=table.plain.get(keys[i]),next=raw&&visiblePaintTarget(raw);
                        if(!exactTarget||!next||next.indexOf(exactTarget)!==0){count++;break;}
                    }
                }
            }
            result={source:table.plain.get(k),key:k,complete:k===visible,count:visible.length};
        }
        function checkPatterns(list){
            for(var i=0;i<list.length&&count<2;i++){
                var d=list[i],match=patternRelation(d.pattern,visible);
                if(match){count++;result=Object.assign({source:d.raw,count:visible.length},match);}
            }
        }
        checkKeys(index);refreshBindings(index);
        if(index.bound&&count<2){
            checkKeys(index.bound);checkPatterns(index.bound.leading);
            var bucket=index.bound.patterns.get(visible.charAt(0));if(bucket)checkPatterns(bucket);
        }
        if(count>1)return {ambiguous:true};
        if(!result||result.pending)return result?{pending:true}:null;
        if(result.ranges&&physical){
            var offsets=[];
            for(var pos=0;pos<physical.length;pos++)if(!/\s/.test(physical[pos]))offsets.push(pos);
            Object.keys(result.ranges).forEach(function(token){
                var range=result.ranges[token];
                if(range[0]<range[1])result.values[token]=physical.slice(offsets[range[0]],offsets[range[1]-1]+1);
            });
        }
        result.target=visiblePaintTarget(result.source,result.values);return result;
    }
    function screenCatalog(visible,physical,preferComplete){
        if(!visible)return null;
        if(paintCatalogueReady){
            if(!paintCatalogueIndex)paintCatalogueIndex=paintIndex(paintCatalogue);
            return findPaint(paintCatalogueIndex,visible,preferComplete,physical);
        }
        if(paintScope&&visible.indexOf(paintScope.prefix)===0)return findPaint(paintScope.index,visible,preferComplete,physical);
        return undefined;
    }
    function prefixMatch(value,preferComplete){
        var visible=paintKey(value);if(!visible)return null;
        var trusted=screenCatalog(visible,value,preferComplete);
        if(trusted){
            if(trusted.ambiguous||trusted.pending)return {ambiguous:true};
            return trusted.target===undefined?null:trusted;
        }
        if(trusted===undefined&&paintCatalogueExpected)return null;
        if(!lookupIndex){
            var sources=new Set(Object.keys(rawExact));
            Object.keys(exactStartup).forEach(function(raw){if(!exactVariants[raw]||rawExact[raw]!==undefined)sources.add(raw);});
            Object.keys(cache).forEach(function(raw){sources.add(raw);});
            lookupIndex=paintIndex(sources);
        }
        var found=findPaint(lookupIndex,visible,preferComplete,value);
        if(found&&found.pending)return {ambiguous:true};
        if(trusted===null&&paintCatalogueExpected&&found&&!found.complete)return null;
        return found;
    }
    function safePlain(s){return typeof s==="string" && s.length>0 && s.length<=6000 && !/[\\\x00-\x1f<>]/.test(s);}
    function canCollect(b){return b && b._context && typeof b._context.getImageData==="function" && typeof b.measureTextWidth==="function";}
    function styleOf(b){var s={};styleKeys.forEach(function(k){s[k]=b[k];});return s;}
    function sameStyle(a,b){return styleKeys.every(function(k){return a[k]===b[k];});}
    function withStyle(b,style,operation){
        var old=styleOf(b);try{styleKeys.forEach(function(k){b[k]=style[k];});return operation();}
        finally{styleKeys.forEach(function(k){b[k]=old[k];});}
    }
    function trimBlocks(b,area){
        for(var i=activeBlocks.length-1;i>=0;i--){
            var block=activeBlocks[i];
            if(block.bitmap===b&&(!area||intersects(block.area,area))){blockBytes-=block.bytes;activeBlocks.splice(i,1);if(glyphRuns.get(b)===block)glyphRuns.delete(b);}
        }
    }
    function customMutation(b,area){
        if(paintBatches.has(b))flushPaints(b);
        trimBlocks(b,area);
        var run=glyphRuns.get(b);
        if(run&&(!area||intersects(run.area,area)))glyphRuns.delete(b);
    }
    function collectPaint(b,original,args){
        var value=args[0],x=Number(args[1]),y=Number(args[2]),height=Number(args[4]);
        if(!enabled||!canCollect(b)||!safePlain(value)||!isFinite(x+y+height)||height<=0||height>256||
            x<0||y<0||x>=b.width||y>=b.height||args[5]&&args[5]!=="left")return false;
        var batch=paintBatches.get(b);
        if(!batch){batch=[];paintBatches.set(b,batch);}
        if(batch.length>=2048){flushPaints(b);return false;}
        var line=windowLine && windowLine.bitmap===b?windowLine:null;
        var state=drawingState&&drawingState.state;
        batch.push({args:args.slice(),style:styleOf(b),original:original,x:x,y:y,h:height,line:line,full:state&&(!line||state.text===line.source)?state.text:null,state:state,index:state&&state.index});
        if(!paintScheduled){paintScheduled=true;Promise.resolve().then(function(){paintScheduled=false;flushPaints();});}
        return true;
    }
    function rawDraw(b,c){withStyle(b,c.style,function(){c.original.apply(b,c.args);});}
    function makeRows(b,calls){
        var rows=[];
        calls.forEach(function(c){
            var row=rows[rows.length-1],s=c.args[0],isGlyph=glyphArray(s).length===1;
            if(row&&row.y===c.y&&row.h===c.h&&sameStyle(row.style,c.style)&&
                (c.line&&row.line===c.line||isGlyph&&row.glyph&&Math.abs(row.right-c.x)<2)){
                row.index=c.index;row.witnessedFull=row.witnessedFull||!!(c.full&&c.index<c.full.length);row.source+=s;row.right=c.x+withStyle(b,c.style,function(){return b.measureTextWidth(s);});row.calls.push(c);return;
            }
            rows.push({x:c.x,y:c.y,h:c.h,line:c.line,glyph:isGlyph&&!c.line,full:c.full,state:c.state,index:c.index,witnessedFull:!!(c.full&&c.index<c.full.length),style:c.style,source:s,
                right:c.x+withStyle(b,c.style,function(){return b.measureTextWidth(s);}),calls:[c]});
        });
        return rows;
    }
    function rowWidth(b,r){
        var w=r.line?r.line.width:r.glyph?b.width-r.x:Number(r.calls[0].args[3]);
        return Math.max(1,Math.min(b.width-r.x,r.columnWidth||Infinity,w>0?w:b.width-r.x));
    }
    // Each unit is a word (including Hangul), or a CJK grapheme, together
    // with punctuation that must travel with it. Spaces stay inside French quotes.
    var paintOpen="([{（［｛「『【〔〖〘〚《〈«‹“‘„‚¿¡",paintClose=".,!?;:)]}，。、！？；：）］｝」』】〕〗〙〛》〉”’»›…‥％%｡､";
    function paintUnits(paragraph){
        var units=[],space="",opening="",word="",germanQuote=false;
        function add(text){units.push({before:space,text:opening+text});opening="";space="";}
        function flush(){if(word){add(word);word="";}}
        var chars=glyphArray(paragraph);
        for(var i=0;i<chars.length;i++){
            var ch=chars[i],next=chars[i+1]||"";
            if(/\s/.test(ch)){flush();if(opening)opening+=ch;else space+=ch;continue;}
            if((ch==="'"||ch==="’"||ch==="-")&&word&&next&&!/[\s.,!?;:]/.test(next)){word+=ch;continue;}
            var quote=ch==='"'||ch==="'",close=paintClose.indexOf(ch)>=0||quote&&!space&&!opening&&(word||units.length)
                ||ch==="“"&&germanQuote;
            if(ch==="„")germanQuote=true;else if(ch==="“"&&close)germanQuote=false;
            if(close){
                flush();
                if(units.length&&!opening){var last=units[units.length-1];last.text+=space+ch;space="";}
                else opening+=ch;
            }else if(paintOpen.indexOf(ch)>=0||quote){flush();opening+=ch;}
            else if(/[\u3005-\u30ff\u3400-\u9fff\uf900-\ufaff]/.test(ch)||ch.codePointAt(0)>=0x20000&&ch.codePointAt(0)<=0x323af){
                flush();while(i+1<chars.length&&/[\u3099\u309a\ufe00-\ufe0f]/.test(chars[i+1]))ch+=chars[++i];add(ch);
            }else word+=ch;
        }
        flush();if(opening){if(units.length)units[units.length-1].text+=space+opening;else add("");}
        return units;
    }
    function wrapBlock(b,text,width,slots){
        var authored=text.split(/\r?\n/);
        var paragraph=authored.reduce(function(left,right){
            if(!left||!right||paintOpen.indexOf(left.slice(-1))>=0||paintClose.indexOf(right.charAt(0))>=0||
                right.charAt(0)==="“"&&left.lastIndexOf("„")>left.lastIndexOf("“"))return left+right;
            return fold(left,right);
        });
        var units=paintUnits(paragraph);
        if(authored.length===slots){
            // Preserve authored line breaks only between the same word/punctuation
            // units used for automatic reflow, including locale-specific quotes.
            var boundaries=new Set(),offset=0;
            units.forEach(function(unit){offset+=paintKey(unit.text).length;boundaries.add(offset);});
            offset=0;
            if(authored.every(function(line){
                offset+=paintKey(line).length;
                return !line.trim()||boundaries.has(offset)&&b.measureTextWidth(line)<=width;
            }))return authored;
        }
        function fit(limit){
            var lines=[],line="";
            units.forEach(function(unit){
                var combined=line?line+unit.before+unit.text:unit.text;
                if(line&&b.measureTextWidth(combined)>limit){lines.push(line);line=unit.text;}
                else line=combined;
            });
            if(line)lines.push(line);return lines;
        }
        var lines=fit(width);if(lines.length<=slots)return lines;
        // Find the least compression that fits the original row boxes. Bitmap.drawText
        // uses canvas maxWidth for an indivisible word wider than the physical box.
        var low=width,high=Math.max(width,Math.ceil(b.measureTextWidth(paragraph)));
        while(high-low>1){var mid=Math.floor((low+high)/2);if(fit(mid).length>slots)low=mid;else high=mid;}
        return fit(high);
    }
    // A row position is a place to look for continuity, never proof of a sentence.
    var rowHistory=new WeakMap(),paintTick=0;
    function rowSlot(r){return r.x+"/"+r.y+"/"+r.h;}
    function historyFor(b){
        var map=rowHistory.get(b);if(!map){map=new Map();rowHistory.set(b,map);}return map;
    }
    function nextLine(a,b){return Math.abs(a.x-b.x)<=1&&Math.abs(a.y+a.h-b.y)<=Math.max(2,Math.min(12,a.h/3))&&a.h===b.h&&sameStyle(a.style,b.style);}
    function signatures(rows){return rows.map(function(r){return r.source;});}
    function extendsRows(before,after){
        if(!before||!before.length||after.length<before.length)return false;
        for(var i=0;i<before.length-1;i++)if(before[i]!==after[i])return false;
        var last=before.length-1;
        return after[last].indexOf(before[last])===0 &&
            (after[last]!==before[last] || after.length>before.length);
    }
    function rowGap(a,b){
        if(!a.h||a.h!==b.h||Math.abs(a.x-b.x)>1||!sameStyle(a.style,b.style))return 0;
        var steps=Math.round((b.y-a.y)/a.h);
        return steps>=2&&steps<=8&&Math.abs(b.y-a.y-steps*a.h)<=Math.max(2,a.h/4)?steps-1:0;
    }
    function pageRowText(rows){
        return rows.map(function(row,i){return (i?"\n".repeat(1+rowGap(rows[i-1],row)):"")+row.source;}).join("");
    }
    function pageContinues(rows,following){
        var tail=rows[rows.length-1];
        if(nextLine(tail,following))return true;
        var gap=rowGap(tail,following);
        if(!gap)return false;
        var before=pageRowText(rows),after=before+"\n".repeat(gap+1)+following.source;
        var hit=screenCatalog(paintKey(after))||prefixMatch(after,false);
        if(!hit||!hit.source||hit.ambiguous)return false;
        var pos=0,lines=hit.source.split(/\r?\n/);
        for(var i=0;i<lines.length-1;i++){
            pos+=paintKey(lines[i]).length;
            if(pos!==paintKey(before).length)continue;
            var blanks=0;while(i+1<lines.length&&!lines[i+1].trim()){blanks++;i++;}
            if(blanks===gap)return true;
        }
        return false;
    }
    function joinedHit(rows,locked){
        var visible=pageRowText(rows);
        var hit=prefixMatch(visible,rows.length>1&&!locked&&rows.every(function(r){return !r.glyph&&!r.state;}));
        if(!hit||hit.ambiguous||hit.target===undefined||locked&&locked!==hit.source)return null;
        // Preserve native typewriter cadence when the visible text already has the
        // spelling and spaces of its source. The key used for identity stays raw.
        var ordinary=hit.source.replace(/\r?\n/g," "),shown=signatures(rows).reduce(fold);
        if(ordinary.indexOf(shown)===0){hit.key=ordinary;hit.count=shown.length;}
        return hit;
    }
    function portion(target,source,end){
        if(end>=source.length)return target;
        if(skipping(activeMessage()))return target;
        // The caller has a unique full source for this native paint operation.
        // Scale the translated prefix with the game's cursor, preserving grapheme pairs.
        var glyphs=glyphArray(target);
        if(/[\\{}]/.test(target))return target;
        var visible=Math.max(1,Math.floor(glyphs.length*end/Math.max(1,source.length)));
        return glyphs.slice(0,visible).join("");
    }
    function blockValue(block){
        if(block.rowPage)return block.pageDisplay;
        var rows=block.rows,tail=rows[rows.length-1];
        // A foreground answer obtained during this native reveal is applied atomically.
        var onScreen=bitmapIds.has(block.bitmap)&&paintPages.get(bitmapIds.get(block.bitmap)+":"+rowSlot(rows[0]));
        if(onScreen&&(onScreen.conflictNow||onScreen.fallback)&&paintKey(signatures(rows).join(""))===paintKey(onScreen.flat)){
            return paintFallbacks.get(onScreen.flat);
        }
        if(onScreen&&onScreen.cold){
            var native=paintKey(signatures(rows).join("")),rel=patternRelation(paintProjection(paintParts(onScreen.cold)),native);
            if(rel&&!rel.complete)return undefined;
        }
        // A reply to an earlier pause is valid only for that exact whole source.
        // Applying it to one physical row would leave the growing page half translated.
        // The first glyph on the next row can be a space. A trimmed cache
        // hit for the previous row must not complete and split this reveal.
        if(block.reveal&&block.reveal.continued&&!block.reveal.settled&&!tail.full)return undefined;
        if(rows.length>1&&!tail.full&&!joinedHit(rows,null)){
            var independentRows=rows.map(function(row){return exact(key(row.source));});
            if(independentRows.every(function(value){return value!==undefined;})){block.complete=true;return independentRows;}
        }
        if(block.reveal&&!tail.full){
            if(block.reveal.settled){var ready=translated(block.reveal.source);if(ready!==undefined)return ready;}
            // A longer preloaded whole page may own this reveal. Never paint an
            // exact translation for just the current, still-growing prefix.
            var known=joinedHit(rows,block.locked);
            if(known&&known.complete){block.complete=true;return known.target;}
            if(known&&known.key&&(!known.complete||block.locked===known.source||block.atomicLines)){
                block.locked=known.source;return portion(known.target,known.key,known.count);
            }
            return undefined;
        }
        if(block.drift)return undefined;
        if(tail.full && tail.index>0 && rows.every(function(r){return r.state===tail.state;})){
            var target=translated(tail.full);
            if(target!==undefined){block.complete=tail.index>=tail.full.length;return portion(target,tail.full,tail.index);}
            // A finished native state with explicit line breaks gives actual
            // boundaries. An incomplete state or visual wrap does not.
            if(rows.length>1&&tail.index>=tail.full.length&&signatures(rows).join("\n")===tail.full.replace(/\r\n/g,"\n")){
                block.complete=true;
                return rows.map(function(row){return translated(row.source);});
            }
        }
        if(rows.length===1&&!block.typing&&!rows[0].glyph){
            var marked=labelParts(rows[0].source);
            if(marked){var canonical=labelValue(rows[0].source);if(canonical!==undefined)return canonical;}
            var possibleWhole=prefixMatch(rows[0].source,false);
            var label=possibleWhole&&possibleWhole.ambiguous?undefined:labelValue(rows[0].source);if(label!==undefined){block.complete=true;return label;}
        }
        var hit=joinedHit(rows,block.locked);
        if(hit){block.complete=hit.complete;block.locked=hit.complete?null:hit.source;return hit.complete?hit.target:portion(hit.target,hit.key,hit.count);}
        if(rows.length!==1){
            var perRow=rows.map(function(r){return translated(r.source);});
            return perRow.every(function(value){return value!==undefined;})?perRow:undefined;
        }
        var raw=rows[0].source;
        var relation=prefixMatch(raw,false);
        var result=relation&&relation.ambiguous?undefined:translated(raw);
        if(result!==undefined)return result;
        return undefined;
    }
    function sameDisplay(a,b){
        return a===b || Array.isArray(a)&&Array.isArray(b)&&a.length===b.length&&a.every(function(v,i){return v===b[i];});
    }
    function drawBlock(block,wanted,restore){
        var b=block.bitmap;if(restore)b._context.putImageData(block.image,block.area.x,block.area.y);
        if(wanted===undefined || Array.isArray(wanted)){
            block.rows.forEach(function(r,i){
                if(!wanted || wanted[i]===undefined){r.calls.forEach(function(c){rawDraw(b,c);});return;}
                var call=r.calls[0],args=call.args.slice();args[0]=wanted[i];args[3]=rowWidth(b,r);
                withStyle(b,r.style,function(){call.original.apply(b,args);});
            });
        }
        else{
            var first=block.rows[0];withStyle(b,first.style,function(){
                var width=block.layoutWidth;
                var lines=wrapBlock(b,wanted,width,block.rows.length);
                lines.forEach(function(s,i){if(!s)return;var r=block.rows[i];var args=r.calls[0].args.slice();
                    args[0]=s;args[1]=r.x;args[2]=r.y;args[3]=width;withStyle(b,r.style,function(){r.calls[0].original.apply(b,args);});});
            });
        }
        block.shown=wanted;
        if(b._setDirty)b._setDirty();else if(b._baseTexture&&b._baseTexture.update)b._baseTexture.update();
    }
    function prevGlyph(b,first){
        if(!first.glyph&&!first.state)return null;
        var p=glyphRuns.get(b);if(!p||p.rows.length>32)return null;
        var tail=p.rows[p.rows.length-1];
        if(!sameStyle(first.style,tail.style)||first.h!==tail.h||!first.glyph&&first.state!==tail.state)return null;
        if(tail.y===first.y && Math.abs(first.x-tail.right)<2)return p;
        if(nextLine(tail,first) && (!p.complete&&p.typing&&Math.abs(tail.y+tail.h-first.y)<=2||tail.state&&tail.state===first.state||joinedHit(p.rows.concat(first),p.locked)))return p;
        return null;
    }
    function appendGlyphs(previous,rows){
        var combined=previous.rows.slice(),tail=combined[combined.length-1],first=rows[0];
        if(first.y===tail.y){
            combined[combined.length-1]=Object.assign({},tail,{source:tail.source+first.source,right:first.right,
                calls:tail.calls.concat(first.calls),full:first.full,index:first.index,state:first.state,witnessedFull:tail.witnessedFull||first.witnessedFull});
            return combined.concat(rows.slice(1));
        }
        return combined.concat(rows);
    }
    function paintRows(b,rows,previous){
        var additions=rows;
        if(previous)rows=appendGlyphs(previous,rows);
        var first=rows[0],last=rows[rows.length-1],parts=signatures(rows),history=historyFor(b),id=rowSlot(first);
        var old=history.get(id),equal=old&&old.parts.length===parts.length&&old.parts.every(function(s,i){return s===parts[i];});
        var growing=!!previous||!!(old&&sameStyle(old.style,first.style)&&extendsRows(old.parts,parts));
        var typing=growing&&!(old&&old.complete)||equal&&old.typing,locked=(growing||equal)&&old?old.locked:null;
        // Use the declared row boxes. Outline padding borrowed from neighbouring rows would invalidate their pending translations.
        var x=Math.max(0,Math.floor(first.x)),y=Math.max(0,Math.floor(first.y));
        var width=Math.max.apply(null,rows.map(function(r){return rowWidth(b,r);}));
        if(rows.length>1&&rows.every(function(row){return row.glyph&&!row.line;})){
            var observedWidth=Math.max.apply(null,rows.slice(0,-1).map(function(row){return row.right-row.x;}));
            if(observedWidth>0)width=Math.min(width,observedWidth);
        }
        // The final physical row may extend past an earlier soft wrap. Restore
        // every source glyph while keeping the original translation wrap width.
        var covered=width;
        if(rows.length>1&&last.glyph)covered=Math.max(width,last.right-first.x);
        var area={x:x,y:y,w:Math.min(b.width,Math.ceil(first.x+covered))-x,h:Math.min(b.height,Math.ceil(last.y+last.h))-y};
        var bytes=area.w*area.h*4;
        var oldBlock=previous;
        for(var at=activeBlocks.length-1;!oldBlock&&at>=0;at--){
            var candidateBlock=activeBlocks[at];
            if(candidateBlock.bitmap===b&&candidateBlock.rows[0].x===first.x&&candidateBlock.rows[0].y===first.y&&candidateBlock.rows[0].h===first.h)oldBlock=candidateBlock;
        }
        var sameArea=oldBlock&&oldBlock.area.x===area.x&&oldBlock.area.y===area.y&&oldBlock.area.w===area.w&&oldBlock.area.h===area.h;
        var image;
        try{
            if(bytes<=0||bytes>4*1024*1024||parts.join("").length>6000)throw new RangeError();
            if(oldBlock&&!sameArea)b._context.putImageData(oldBlock.image,oldBlock.area.x,oldBlock.area.y);
            image=sameArea?oldBlock.image:b._context.getImageData(x,y,area.w,area.h);
        }catch(_){additions.forEach(function(r){r.calls.forEach(function(c){rawDraw(b,c);});});return;}
        trimBlocks(b,area);forget(b,area);
        while(activeBlocks.length&&(blockBytes+bytes>16*1024*1024||activeBlocks.length>=256)){
            var evicted=activeBlocks.shift();blockBytes-=evicted.bytes;
            if(glyphRuns.get(evicted.bitmap)===evicted)glyphRuns.delete(evicted.bitmap);
        }
        if(!bitmapIds.has(b))bitmapIds.set(b,++bitmapSerial);
        var generation=old&&(equal||growing)?old.generation:++paintGeneration;
        var slot="bitmap."+bitmapIds.get(b)+"."+generation+"."+id.replace(/\//g,".");
        var block={bitmap:b,slot:slot,surfaceStamp:startupId?surfaceStamp(b):null,rows:rows,layoutWidth:Math.min(b.width,Math.ceil(first.x+width))-first.x,area:area,image:image,bytes:bytes,source:parts.join("\n"),typing:typing,locked:locked,
            atomicLines:!previous&&rows.length>1&&rows.every(function(row){return row.line&&!row.glyph;}),
            drift:!!((growing||equal)&&old&&old.drift)||!!(locked&&!joinedHit(rows,locked)),
            since:equal?old.since:paintTick,probeAt:equal?old.probeAt:0};
        if(growing&&old&&old.reveal&&old.reveal.source!==parts.reduce(fold)){
            blockFragment("rpg.progressive",old.reveal.source);
            if(old.reveal.sent&&growthEvidence.length<128&&(previous||parts.reduce(fold).length-old.reveal.source.length<=2)){
                growthEvidence.push({before:old.reveal.source,after:parts.reduce(fold),slot:slot});
            }
        }
        if(typing){
            block.reveal=equal&&old.reveal ? old.reveal : {
                source:last.full&&last.index===last.full.length&&rows.every(function(r){return r.state===last.state;})&&
                    parts.join("")===last.full ? last.full : parts.reduce(fold),
                changedAt:Date.now(),sent:false,
                continued:!!(growing&&old&&old.reveal&&(old.reveal.sent||old.reveal.continued))
            };
        }
        // A bitmap row may finish while a lower row is still typing. Only the page
        // coordinator may publish these rows, including on a retained, idle bitmap.
        var progressive=!first.line&&!first.state&&(typing||first.glyph||
            (equal||growing)&&old&&old.progressive||rows.length>1&&rows.some(function(r){return sentenceEnding.test(r.source);}));
        block.rowPage=!!(progressive&&(block.surfaceStamp||surfaceStamp(b)));
        var wanted=blockValue(block);
        history.delete(id);history.set(id,{generation:generation,parts:parts,progressive:progressive,typing:typing,reveal:block.reveal,complete:block.complete,locked:block.locked,drift:block.drift,style:first.style,since:block.since,probeAt:block.probeAt});
        if(history.size>256)history.delete(history.keys().next().value);
        activeBlocks.push(block);blockBytes+=bytes;
        if(last.glyph||last.state)glyphRuns.set(b,block);else glyphRuns.delete(b);
        if(sameArea && sameDisplay(oldBlock.shown,wanted) && sameStyle(oldBlock.rows[0].style,first.style) &&
            (wanted!==undefined||oldBlock.source===block.source)){block.shown=wanted;return;}
        drawBlock(block,wanted,!!sameArea);
    }
    function paintGroup(b,rows){
        for(var i=0;i<rows.length;){
            var first=rows[i],previous=prevGlyph(b,first),old=historyFor(b).get(rowSlot(first)),end=i+1;
            for(var k=rows.length;k>i+1;k--){
                var candidate=rows.slice(i,k),parts=signatures(candidate),tail=candidate[candidate.length-1];
                var continuous=old&&old.typing&&!old.complete&&sameStyle(first.style,old.style)&&
                    (extendsRows(old.parts,parts)&&(parts.length===old.parts.length||glyphArray(tail.source).length<=2)||
                    old.parts.length===parts.length&&old.parts.every(function(s,n){return s===parts[n];}));
                if(continuous||first.state&&candidate.every(function(r){return r.state===first.state;})||
                    joinedHit(candidate,null)){end=k;break;}
            }
            paintRows(b,rows.slice(i,end),previous);i=end;
        }
    }
    function flushPaints(only){
        paintBatches.forEach(function(calls,b){
            if(only&&b!==only)return;paintBatches.delete(b);
            var rows=makeRows(b,calls),group=[];
            var sorted=rows.slice().sort(function(a,c){return a.y-c.y||a.x-c.x;});
            for(var j=1;j<sorted.length;j++){
                var left=sorted[j-1],right=sorted[j];
                if(left.y===right.y&&right.x>left.x)left.columnWidth=right.x-left.x;
            }
            rows.forEach(function(r){
                if(group.length&&(!nextLine(group[group.length-1],r)||group.length===32)){paintGroup(b,group);group=[];}
                group.push(r);
            });
            if(group.length)paintGroup(b,group);
            reconcilePaintedRows(b);
        });
    }
    // Row-at-a-time redraws leave earlier rows in separate bitmap leases.
    // Only a complete cached page can take ownership of their joint layout.
    function newPaintTotals(){return {receivedNotPainted:0,unpaintedExamples:[],pages:0,catalog:0,first:0,late:0,translated:0,noCandidate:0,ambiguous:0,diverged:0,ambiguousExamples:[],divergedExamples:[]};}
    function notePaintFailure(page,reason,flat){
        if(!page.counted||page[reason])return;
        page[reason]=true;paintTotals[reason]++;
        var list=paintTotals[reason+"Examples"],chars=glyphArray(flat);
        if(list.length<5)list.push({length:chars.length,start:chars.slice(0,20).join("")});
    }
    var paintOwners=new WeakMap(),paintPages=new Map(),paintTotals=newPaintTotals(),paintQueries=[],paintCurrent="",paintCurrentSlot="";
    function paintPageGroups(){
        var groups=new Map();
        activeBlocks.forEach(function(block){
            if(block.rows[0].line||block.rows[0].state)return;
            if(startupId&&!sameSurface(block.bitmap,block.surfaceStamp))return;
            var list=groups.get(block.bitmap);if(!list){list=[];groups.set(block.bitmap,list);}list.push(block);
        });
        return groups;
    }
    function showPaintFallback(bitmap,rows,leases,page){
        var answer=paintFallbacks.get(page.flat);if(typeof answer!=="string")return;
        var width=Math.min.apply(null,leases.map(function(block){return block.layoutWidth;}));
        var lines=withStyle(bitmap,rows[0].style,function(){return wrapBlock(bitmap,answer,width,rows.length);}),offset=0;
        leases.forEach(function(block){
            var display=block.rows.map(function(){return lines[offset++]||"";});
            if(!sameDisplay(block.shown,display))drawBlock(block,display,true);
        });
        if(!page.shown&&page.counted){page.shown=true;paintTotals.translated++;paintTotals.late++;notePaintSwap(page);}
    }
    function notePaintSwap(page){
        if(!page.evidenceMixed)paintedPage(page,page.source||page.rowSource||page.flat);
        if(page.measured||page.skipHit)return;
        page.measured=true;
        var now=Date.now();
        noteSwap(page.finishedAt==null||page.finishedAt===now?"readyAtFinish":"late",page.finishedAt==null?0:now-page.finishedAt);
    }
    function observePaintPages(matches){
        paintQueries=[];paintFallbackRequests=[];paintCurrent="";paintCurrentSlot="";paintConfirmed="";
        matches.forEach(function(reply){
            if(reply&&typeof reply.prefix==="string"&&Array.isArray(reply.candidates))paintScope={prefix:paintKey(reply.prefix),index:paintIndex(new Set(reply.candidates))};
        });
        var groups=paintPageGroups(),visiblePages=new Set();
        groups.forEach(function(blocks,bitmap){
            blocks.sort(function(a,b){return a.area.y-b.area.y;});
            var rows=[],leases=[];
            function examine(){
                if(!rows.length)return;
                var parts=signatures(rows),flat=parts.reduce(fold),first=rows[0],slot=rowSlot(first);
                if(!bitmapIds.has(bitmap))bitmapIds.set(bitmap,++bitmapSerial);
                var id=bitmapIds.get(bitmap)+":"+slot,old=paintPages.get(id);
                var typing=leases.some(function(l){return l.typing;});
                // A custom painter can draw a finished sentence in one call, including after a skip.
                // Short controls and menu labels still follow their independent lookup path.
                var prose=sentenceEnding.test(flat)&&valid(flat)&&paintKey(flat).length>=6&&
                    rows.every(function(r){return !knownLabel(r.source);})&&(startupId||surfaceStamp(bitmap));
                if(!(rows.length>1||first.glyph||typing||old||glyphArray(flat).length===1||prose))return;
                var continuing=old&&(flat===old.flat||flat.indexOf(old.flat)===0);
                var page=continuing?old:{evidenceStart:Date.now(),flat:flat,first:false,counted:false,matched:false,shown:false};
                if(!continuing&&old)closeRowPage(old);
                if(!continuing||flat!==page.flat){
                    var changed=Date.now();
                    if(continuing&&changed>page.changedAt)page.cadence=changed-page.changedAt;
                    page.changedAt=changed;page.finishedAt=null;page.rowPainted=false;
                }
                visiblePages.add(id);paintPages.set(id,page);page.flat=flat;
                leases.forEach(function(lease){paintOwners.set(lease,page);});
                var compact=paintKey(flat);
                var hit=joinedHit(rows,null),candidate=screenCatalog(compact,flat,!!(hit&&hit.complete&&rows.length>1));
                if(!page.counted&&glyphArray(compact).length===1&&hit&&leases[0].shown!==undefined)page.first=true;
                if(!page.counted&&(rows.length>1||typing||prose)){
                    page.counted=true;paintTotals.pages++;if(page.first)paintTotals.first++;
                }
                if(candidate===undefined){
                    // Peers predating the catalogue protocol return a single raw source.
                    for(var m=0;m<matches.length;m++){
                        var reply=matches[m];
                        if(!reply||typeof reply.source!=="string"||!reply.prefix||compact.indexOf(paintKey(reply.prefix))!==0)continue;
                        var legacy=patternRelation(paintProjection(paintParts(reply.source)),compact);
                        if(legacy&&!legacy.pending){candidate=Object.assign({source:reply.source},legacy);break;}
                    }
                }
                if(candidate===undefined&&!paintCatalogueExpected&&hit&&hit.source&&hit.target!==undefined)
                    candidate=hit;
                // A catalogue can contain independent rows rather than the whole page.
                // Starting the next row closes that source, not the visible page.
                if(page.source&&rows.length>1&&sourcesCoverFirstRows(parts,page.source)){
                    page.source=null;page.cold=null;
                }
                var projection=page.source&&paintProjection(paintParts(page.source));
                var relation=projection&&patternRelation(projection,compact);
                // A wildcard can keep absorbing text even after its expected suffix failed
                // to arrive. A settled page must then use the observed complete text.
                var unsettledField=relation&&!relation.complete&&projection.tokens.length&&
                    Date.now()-page.changedAt>=(sentenceEnding.test(flat)?1500:4000);
                if(page.source&&(unsettledField||!relation||relation.pending||candidate&&
                    (candidate.ambiguous||candidate.pending||candidate.source!==page.source))){
                    notePaintFailure(page,"diverged",flat);page.source=null;page.cold=null;page.fallback=true;
                    leases.forEach(function(l){l.locked=null;if(l.shown!==undefined)drawBlock(l,undefined,true);});
                }
                page.conflictNow=!!(candidate&&candidate.ambiguous);
                if(page.conflictNow)notePaintFailure(page,"ambiguous",flat);
                if((page.conflictNow||page.fallback)&&page.counted&&valid(flat)&&
                    Date.now()-page.changedAt>=(sentenceEnding.test(flat)?1500:4000)){
                    if(paintFallbacks.has(flat))showPaintFallback(bitmap,rows,leases,page);
                    else if(allowLive&&paintFallbackRequests.length<16)paintFallbackRequests.push(flat);
                    paintCurrent=flat;paintCurrentSlot=leases[0].slot;
                }
                if(!page.fallback&&candidate&&candidate.source){
                    page.source=candidate.source;
                    if(!page.cold&&translated(page.source)===undefined)page.cold=page.source;
                    relation=candidate;
                }
                var missing=page.counted&&!page.source&&!page.fallback&&candidate!==undefined&&(!candidate||candidate.pending);
                if(!!page.missing!==!!missing){paintTotals.noCandidate+=missing?1:-1;page.missing=missing;}
                if(!page.fallback&&!page.conflictNow&&(!candidate||candidate.source)&&leases.some(function(l){return l.rowPage;})){
                    page.rowSource=pageRowText(rows);
                    if(page.source){
                        paintConfirmed=page.source;paintCurrent=page.source;paintCurrentSlot=leases[0].slot;
                        if(page.counted&&!page.matched){page.matched=true;paintTotals.catalog++;}
                    }else if(!paintCatalogueReady&&paintQueries.length<16&&flat.length<=6000&&paintQueries.indexOf(flat)<0)paintQueries.push(flat);
                    leases.forEach(function(l){l.rowPage=true;});
                    presentRowPage(page,bitmap,rows,leases,true);
                    if(page.finishedAt!=null&&!page.source){paintCurrent=page.rowSource;paintCurrentSlot=leases[0].slot;}
                    return;
                }
                if(page.source){
                    if(page.counted&&!page.matched){page.matched=true;paintTotals.catalog++;}
                    paintConfirmed=page.source;paintCurrent=page.source;paintCurrentSlot=leases[0].slot;
                    if(relation&&relation.complete&&translated(page.source)!==undefined)reconcilePaintedRows(bitmap);
                }else if(!paintCatalogueReady&&paintQueries.length<16&&flat.length<=6000&&paintQueries.indexOf(flat)<0)paintQueries.push(flat);
                var finished=!!(hit&&hit.complete||page.source&&relation&&relation.complete||page.waitedComplete);
                if(page.counted&&skipping(activeMessage())&&!page.skipRecorded){
                    page.skipRecorded=true;
                    page.skipHit=!!(hit&&hit.target!==undefined&&hit.target!==hit.source);
                    noteSwap(page.skipHit?"skipTranslated":"skipOriginal",0);
                }
                if(finished&&page.finishedAt==null){page.finishedAt=Date.now();if(page.counted)finishedPage(page,page.source||flat,!!(hit&&hit.target!==undefined&&hit.target!==hit.source));}
                if(page.counted&&!page.shown&&hit&&hit.complete&&hit.target!==hit.source){
                    page.shown=true;paintTotals.translated++;notePaintSwap(page);
                    if(page.cold||page.waitedComplete)paintTotals.late++;
                }
                // Catalogue misses still need a foreground source. Geometry alone can also
                // describe adjacent buttons, so only claim settled prose on the same surface.
                page.stableProse=!!prose&&!(hit&&!hit.complete)&&(!typing||leases.length>1)&&!page.source&&!page.fallback&&!page.conflictNow&&!candidate;
                if(page.stableProse&&Date.now()-page.changedAt>=(typing?1500:300)){
                    var whole=parts.join("\n");
                    if(allowLive){text(whole,null,true);noteSlot(whole,leases[0].slot);}
                    paintCurrent=whole;paintCurrentSlot=leases[0].slot;
                }
                if(!page.shown&&(page.stableProse&&paintCurrentSlot===leases[0].slot||page.source&&relation&&relation.complete||leases.some(function(l){return l.reveal&&l.reveal.sent;})))page.waitedComplete=true;
                if(!paintCurrent&&page.counted&&(hit&&hit.complete||leases[leases.length-1].reveal&&leases[leases.length-1].reveal.settled)){paintCurrent=hit&&hit.complete?hit.source:flat;paintCurrentSlot=leases[0].slot;}
            }
            blocks.forEach(function(l){if(rows.length&&!pageContinues(rows,l.rows[0])){examine();rows=[];leases=[];}rows=rows.concat(l.rows);leases.push(l);});examine();
        });
        paintPages.forEach(function(page,id){if(!visiblePages.has(id)){closeRowPage(page);paintPages.delete(id);}});
    }
    var rowTerminal=Object.create(null), watchedRows=new Set();
    function sourcesCoverFirstRows(parts,source){
        var joined="";
        for(var i=0;i<parts.length-1;i++){
            joined+=paintKey(parts[i]);
            if(joined===paintKey(source))return true;
        }
        return false;
    }
    function closeRowPage(page){
        if(page&&page.evidenceId)evidence("end",page,page.source||page.rowSource||page.flat);
        if(!page||!page.rowSource||!page.rowReceived||page.rowPainted)return;
        paintTotals.receivedNotPainted++;
        if(paintTotals.unpaintedExamples.length<5){
            var chars=glyphArray(page.rowSource);
            paintTotals.unpaintedExamples.push({length:chars.length,start:chars.slice(0,20).join("")});
        }
    }
    function presentRowPage(page,bitmap,rows,leases,observe){
        var sources=signatures(rows),raw=pageRowText(rows),now=Date.now();
        var hit=joinedHit(rows,null),whole=hit&&hit.complete?hit.target:undefined;
        var skip=skipping(activeMessage()),last=sources.length-1;
        // A known multi-row page has an explicit end. A single exact row alone
        // does not say whether the next native draw will start another row.
        var age=now-page.changedAt;
        var settleMs=Math.max(sentenceEnding.test(sources[last])?300:1500,(page.cadence||0)*2);
        var early=false,settled=skip||age>=settleMs||
            whole!==undefined&&sources.length>1&&hit.source.indexOf("\n")>=0;
        if(page.source){
            var relation=patternRelation(paintProjection(paintParts(page.source)),paintKey(raw));
            if(!relation)return;
            whole=page.openedSource===page.source?page.openedTarget:visiblePaintTarget(page.source,relation.values);
            if(whole!==undefined){
                page.rowReceived=true;
                if(!relation.complete&&!skip&&!page.conflictNow&&page.cold!==page.source){
                    page.openedSource=page.source;page.openedTarget=whole;
                }
            }
            if(!relation.complete&&!skip){
                if(whole===undefined||page.cold===page.source||page.conflictNow)return;
                var visible=paintKey(raw),full=paintKey(page.source);
                whole=portion(whole,full,visible.length);
                early=true;
            }
            settled=skip||early||relation.complete&&(whole!==undefined||rows.length>1||age>=settleMs);
        }
        var values=sources.map(function(source){return exact(key(source));});
        if(skip&&!page.skipRecorded){
            page.skipRecorded=true;page.skipHit=whole!==undefined||values.every(function(v){return v!==undefined;});noteSwap(page.skipHit?"skipTranslated":"skipOriginal",0);
        }
        if(whole!==undefined||values.some(function(value){return value!==undefined;}))page.rowReceived=true;
        if(observe&&allowLive&&whole===undefined&&!(hit&&!hit.complete)&&(!page.source||sources.length===1&&settled)){
            // Without a sentence boundary, a physical row can be only a soft wrap.
            // Try the complete page first. If it is terminally rejected, the
            // observed row boundaries still permit individual recovery.
            var softWrap=sources.slice(0,-1).some(function(s,i){return values[i]===undefined&&!sentenceEnding.test(s);});
            if(softWrap&&watchedRows.size<128)watchedRows.add(raw);
            if(softWrap&&!rowTerminal[raw]){
                if(settled&&age>=500){text(raw,null,true);noteSlot(raw,leases[0].slot);}
            }else{
                for(var i=0;i<sources.length;i++){
                    var source=sources[i];
                    if(values[i]!==undefined||!valid(source)||knownLabel(source))continue;
                    if(i===last&&(!settled||age<(sentenceEnding.test(source)?500:4000)))continue;
                    if(watchedRows.size<128)watchedRows.add(source);
                    if(!rowTerminal[source]){text(source,null,true);noteSlot(source,leases[0].slot);}
                }
            }
        }
        if(!settled)return;
        if(!early&&page.finishedAt==null){page.finishedAt=now;if(page.counted)finishedPage(page,page.source||raw,whole!==undefined||values.every(function(v){return v!==undefined;}));}
        var lines;
        if(whole!==undefined){
            var width=Math.min.apply(null,leases.map(function(l){return l.layoutWidth;}));
            var slots=0,physical=rows.map(function(row,n){if(n)slots+=rowGap(rows[n-1],row);return slots++;});
            lines=withStyle(bitmap,rows[0].style,function(){
                if(early&&page.openedTarget&&page.openedTarget.indexOf("\n")>=0){
                    var authored=whole.split(/\r?\n/);
                    return physical.map(function(n){return authored[n]||"";});
                }
                var wrapped=wrapBlock(bitmap,whole,width,slots);
                if(wrapped.some(function(line,n){return line&&physical.indexOf(n)<0;}))return wrapBlock(bitmap,whole,width,rows.length);
                return physical.map(function(n){return wrapped[n]||"";});
            });
        }else{
            if(!values.every(function(v,i){return v!==undefined||rowTerminal[sources[i]]||!valid(sources[i])||knownLabel(sources[i]);}))return;
            lines=values;
        }
        var offset=0;
        leases.forEach(function(lease){
            var display=lease.rows.map(function(){var line=lines[offset++];return whole!==undefined?(line||""):line;});
            lease.pageDisplay=display;
            if(!sameDisplay(lease.shown,display))drawBlock(lease,display,true);
        });
        page.rowPainted=true;
        var partial=whole===undefined&&values.some(function(v){return v!==undefined;})&&
            values.some(function(v,i){return v===undefined&&valid(sources[i])&&!knownLabel(sources[i]);});
        if(partial&&!page.evidenceMixed)evidence("mixed",page,raw,{painted:sources.filter(function(s,i){return values[i]!==undefined;})});
        if(!partial&&page.evidenceMixed)paintedPage(page,page.source||raw);
        page.evidenceMixed=partial;
        if(!page.shown&&page.rowReceived){page.shown=true;paintTotals.translated++;notePaintSwap(page);}
    }
    function reconcilePaintedRows(bitmap){
        var parts=activeBlocks.filter(function(block){return block.bitmap===bitmap;}).sort(function(a,b){return a.area.y-b.area.y;});
        for(var i=0;i<parts.length;i++){
            if(parts[i].rowPage){
                var leases=[parts[i]],rows=parts[i].rows.slice();
                while(i+1<parts.length&&pageContinues(rows,parts[i+1].rows[0])){
                    leases.push(parts[++i]);rows=rows.concat(parts[i].rows);
                }
                var id=bitmapIds.get(bitmap)+":"+rowSlot(rows[0]),page=paintPages.get(id);
                if(page&&page.rowSource===pageRowText(rows)&&page.flat===signatures(rows).reduce(fold))
                    presentRowPage(page,bitmap,rows,leases,false);
                continue;
            }
            var rows=parts[i].rows.slice();
            for(var j=i+1;j<parts.length&&rows.length<32;j++){
                if(!pageContinues(rows,parts[j].rows[0]))break;
                rows=rows.concat(parts[j].rows);
                var hit=joinedHit(rows,null);
                if(!hit||!hit.complete||parts.slice(i,j+1).some(function(block){var page=paintOwners.get(block);return page&&(page.fallback||page.conflictNow);}))continue;
                var width=Math.min.apply(null,parts.slice(i,j+1).map(function(block){return block.layoutWidth;}));
                var physical=[],slots=0;
                rows.forEach(function(row,n){if(n)slots+=rowGap(rows[n-1],row);physical.push(slots++);});
                var wrapped=withStyle(bitmap,rows[0].style,function(){return wrapBlock(bitmap,hit.target,width,slots);});
                var lines=physical.map(function(n){return wrapped[n]||"";});
                if(wrapped.some(function(line,n){return line&&physical.indexOf(n)<0;}))
                    lines=withStyle(bitmap,rows[0].style,function(){return wrapBlock(bitmap,hit.target,width,rows.length);});
                var offset=0;
                for(var k=i;k<=j;k++){
                    var lease=parts[k],display=lease.rows.map(function(){return lines[offset++]||"";});
                    if(!sameDisplay(lease.shown,display))drawBlock(lease,display,true);
                }
                i=j;break;
            }
        }
    }
    function stableSource(block){
        if(block.reveal||block.shown!==undefined||block.drift||block.rows.length!==1||paintTick-block.since<3)return null;
        var r=block.rows[0],source=r.full||r.source;
        if(r.full&&r.index<r.full.length&&r.source!==r.full)return null;
        if(!valid(source)||glyphArray(source.trim()).length<2)return null;
        // A single stable draw can be an entire button caption even when a
        // longer catalogue line begins with it. A partial reveal cannot.
        var exact=r.calls.length===1&&!r.glyph&&paintCatalogueReady&&paintCatalogue.has(source);
        if(!exact&&prefixMatch(source,false))return null;
        if(!r.full&&r.glyph&&r.calls.length===1)return null;
        return source;
    }
    var sentenceEnding=/[.!?。！？…‥؟।॥｡．][\s"'’”»›」』】〕〗〙〛〉》）)\]}]*$/;
    function requestFinishedReveal(block,now){
        var reveal=block.reveal;
        if(block.rowPage||reveal.sent||paintTick-block.since<3)return;
        var source=reveal.source,tail=block.rows[block.rows.length-1];
        if(now-reveal.changedAt<(sentenceEnding.test(source)?1500:4000))return;
        // A supplied engine cursor is stronger evidence than time spent paused.
        if(tail.full&&tail.index<tail.full.length&&source!==tail.full)return;
        if(!valid(source)||glyphArray(source.trim()).length<2)return;
        var hit=prefixMatch(source,false);
        if(hit&&(!hit.complete||hit.ambiguous)&&exact(key(source))===undefined&&!sentenceEnding.test(source))return;
        reveal.settled=true;
        var found=translated(source);
        if(found!==undefined){if(block.shown!==found)drawBlock(block,found,true);return;}
        text(source,null,true);
        if(pending[key(source)]){reveal.sent=true;noteSlot(source,block.slot);}
    }
    function observeStableBlocks(liveFill){
        paintTick++;
        var now=Date.now();
        activeBlocks.forEach(function(block){
            var page=paintOwners.get(block);
            if(page&&(page.conflictNow||page.fallback||page.stableProse))return;
            if(page&&page.source){
                var atRest=block.reveal&&page.flat===block.reveal.source&&sentenceEnding.test(page.flat)&&now-block.reveal.changedAt>=1500;
                // A completed new sentence may share its opening with an earlier page.
                var projected=paintProjection(paintParts(page.source));
                var rel=patternRelation(projected,paintKey(page.flat));
                if(!atRest||rel&&rel.complete||projected.tokens.length)return;
                page.source=null;page.cold=null;
            }
            if(block.rowPage)return;
            if(block.reveal){if(liveFill)requestFinishedReveal(block,now);return;}
            var source=stableSource(block);if(source){text(source,null,true);noteSlot(source,block.slot);}
        });
    }
    function catalogCandidates(){
        var now=Date.now(),candidates=[];
        activeBlocks.forEach(function(block){
            if(now<block.probeAt||candidates.length>=8)return;
            var source=stableSource(block);
            if(source&&paintCatalogueReady){
                var hit=screenCatalog(paintKey(source),source,paintCatalogue.has(source));
                if(hit&&hit.complete&&hit.source)source=hit.source;
                else if(hit)source=null;
            }
            if(source&&candidates.indexOf(source)<0){block.probeAt=now+2500;candidates.push(source);}
        });return candidates;
    }
    // Repaint only a unique, still-visible owner of a bitmap that was drawn in memory.
    var ownerMap=new WeakMap(),ownerParents=new WeakMap(),ownerScene=null,ownerFrame=-1;
    function surfaceStamp(bitmap){
        try{
            var scene=g.SceneManager&&g.SceneManager._scene;
            if(!scene||!bitmap||!bitmap._context||bitmap._url||bitmap._image||bitmap.destroyed||bitmap._destroyed)return null;
            var frame=g.Graphics&&typeof g.Graphics.frameCount==="number"?g.Graphics.frameCount:paintTick;
            if(scene!==ownerScene||frame!==ownerFrame){
                ownerScene=scene;ownerFrame=frame;ownerMap=new WeakMap();ownerParents=new WeakMap();
                var stack=[scene],seen=new Set();
                function register(surface,node){
                    if(surface)ownerMap.set(surface,ownerMap.has(surface)?null:node);
                }
                while(stack.length&&seen.size<8192){
                    var n=stack.pop();if(!n||seen.has(n))continue;
                    seen.add(n);
                    if(g.Window_Base&&n instanceof g.Window_Base)register(n.contents,n);
                    var surface=n.bitmap;
                    if(surface){
                        var parent=n;
                        while((parent=ownerParents.get(parent))){
                            if(parent.contents===surface&&(n===parent._contentsSprite||n===parent._windowContentsSprite))break;
                        }
                        if(!parent)register(surface,n);
                    }
                    var children=n.children||[];
                    for(var j=0;j<children.length;j++){
                        if(children[j]&&!seen.has(children[j])){ownerParents.set(children[j],n);stack.push(children[j]);}
                    }
                }
                if(stack.length)ownerMap=new WeakMap();
            }
            var owner=ownerMap.get(bitmap);
            if(!owner||owner.contents!==bitmap&&owner.bitmap!==bitmap)return null;
            var state=[],current=owner;
            while(current&&state.length<64){
                if(current.visible===false||current.renderable===false||current.alpha===0||current.opacity===0||
                    current.destroyed||current._destroyed)return null;
                var crop=current._frame||{};
                state.push([current,current.x,current.y,current.scale&&current.scale.x,current.scale&&current.scale.y,current.rotation,
                    current.anchor&&current.anchor.x,current.anchor&&current.anchor.y,crop.x,crop.y,crop.width,crop.height]);
                if(current===scene)return {scene:scene,owner:owner,state:state};
                current=ownerParents.get(current);
            }
        }catch(_){}
        return null;
    }
    function sameSurface(bitmap,stamp){
        if(!stamp)return false;
        var now=surfaceStamp(bitmap);
        return !!now&&stamp.scene===now.scene&&stamp.owner===now.owner&&stamp.state.length===now.state.length&&stamp.state.every(function(a,i){
            return a.every(function(v,j){return now.state[i][j]===v;});
        });
    }
    function refreshBlocks(guard){
        if(guard)ownerFrame=-1;
        flushPaints();
        var visited=new Set();
        activeBlocks.forEach(function(block){
            if(guard){
                var simple=block.rows.length===1&&block.rows[0].calls.length===1;
                if(simple&&!sameSurface(block.bitmap,block.surfaceStamp)||!simple&&guard!=="live")return;
            }
            visited.add(block.bitmap);
            var wanted=enabled?blockValue(block,false):undefined;
            if(!sameDisplay(wanted,block.shown))drawBlock(block,wanted,true);
        });
        if(enabled)visited.forEach(reconcilePaintedRows);
    }

    function protectedWindow(w){return !!((g.Window_NameInput&&w instanceof g.Window_NameInput)||(g.Window_NameEdit&&w instanceof g.Window_NameEdit));}
    // Whole dialogue is translated before the engine reveals it. Never translate
    // its individual glyphs again, nor character keyboards or editable names.
    function passthrough(original){return function(){displayDepth++;try{return original.apply(this,arguments);}finally{displayDepth--;}};}
    var plainWindowDraw=null;
    function nameAction(owner,value){
        // Stock MV refresh and MZ drawItem both use the last two command
        // cells of the 90-key table. Never translate an editable name or
        // any input character, even if the same glyph has a cached word.
        if(!g.Window_NameInput||!(owner instanceof g.Window_NameInput)||typeof owner.table!=="function"||
            typeof value!=="string"||value.length<2)return false;
        try{
            var table=owner.table(),row=table&&table[owner._page];
            return Array.isArray(row)&&row.length===90&&row.indexOf(value)>=88;
        }catch(_){return false;}
    }
    function draw(original){return function(value){
        if(measuringPicture&&measuringPicture.window===this&&value===measuringPicture.source){
            var drawArgs=Array.prototype.slice.call(arguments);
            drawArgs[0]=measuringPicture.display;
            return passthrough(original).apply(this,drawArgs);
        }
        if(enabled&&nameAction(this,value)){
            var buttons=Array.prototype.slice.call(arguments);buttons[0]=text(value,this,true,"rpg.nameCommand");
            var bitmap=this.contents,width=Number(buttons[3]),size=bitmap&&bitmap.fontSize;
            if(buttons[0]!==value&&size>0&&width>0&&typeof bitmap.measureTextWidth==="function"){
                // MV and MZ pass the inner command box after cell padding.
                // Avoid canvas maxWidth horizontally squashing just the glyphs.
                try{
                    var measured=bitmap.measureTextWidth(buttons[0]);
                    if(measured>width&&isFinite(measured)){
                        bitmap.fontSize=Math.max(1,Math.floor(size*width/measured));
                        while(bitmap.fontSize>1&&bitmap.measureTextWidth(buttons[0])>width){
                            var current=bitmap.fontSize;bitmap.fontSize=current-1;
                            if(bitmap.fontSize>=current)break;
                        }
                    }
                    return passthrough(original).apply(this,buttons);
                }finally{bitmap.fontSize=size;}
            }
            return passthrough(original).apply(this,buttons);
        }
        if(protectedWindow(this)||(g.Window_Message&&this instanceof g.Window_Message)||this._fusionDrawing)return passthrough(original).apply(this,arguments);
        var a=Array.prototype.slice.call(arguments);
        // Keep a speaker name attached to its name box so a late result can
        // refresh this page, even when the plugin draws individual glyphs.
        if(enabled && !localizedPlainOwner && !(typeof g.Window_NameBox==="function"&&this instanceof g.Window_NameBox) &&
            typeof value==="string" && safePlain(value.replace(/[\r\n]/g," ")) && canCollect(this.contents) &&
            !(g.Window_Selectable && this instanceof g.Window_Selectable) && !(g.Window_Command && this instanceof g.Window_Command) && (a[4]==null||a[4]==="left")){
            if(Number(a[2])>=this.contents.height||Number(a[2])<0)return passthrough(original).apply(this,a);
            var prior=windowLine;
            windowLine={bitmap:this.contents,source:value,width:Number(a[3])||this.contents.width-Number(a[1])};
            this._fusionDrawing=true;displayDepth++;
            try{return original.apply(this,a);}finally{displayDepth--;this._fusionDrawing=false;windowLine=prior;}
        }
        a[0]=(g.Window_Command&&this instanceof g.Window_Command)||menuWindow(this)?commandLabel(value,this,true):text(value,this,true);this._fusionDrawing=true;
        var previous=plainWindowDraw;plainWindowDraw={owner:this,raw:value,shown:a[0]};
        displayDepth++;try{return original.apply(this,a);}finally{displayDepth--;plainWindowDraw=previous;this._fusionDrawing=false;}
    };}
    var styleKeys=["fontFace","fontSize","fontBold","fontItalic","textColor","outlineColor","outlineWidth","paintOpacity"];
    var drawingState=null,states=new WeakMap(),singleLabels=new Map(),checkDrawings=false,nextPassiveScan=0;
    function singleDraw(bitmap,original,args){
        var source=args[0],previous=singleLabels.get(bitmap),area=drawArea(bitmap,args);
        if(previous){
            if(previous.source===source&&previous.x===args[1]&&previous.y===args[2])return;
            previous.last=Date.now();
            previous.ambiguous=true;
            forget(bitmap,area);singleLabels.set(bitmap,previous);return;
        }
        forget(bitmap,area);
        if(!enabled||!valid(source)||outputs[source]||/^[A-Za-z]$/.test(source)||singleLabels.size>=256)return;
        var narrow=Number(args[3])>0&&Number(args[3])<2*(Number(bitmap.fontSize)||16);
        var record=narrow?null:captureLine(bitmap,original,args,source);
        if(record)record.pendingGlyph=true;
        singleLabels.set(bitmap,{source:source,x:args[1],y:args[2],record:record,last:Date.now(),ambiguous:narrow});
    }
    function submitSingleLabels(){
        singleLabels.forEach(function(label,bitmap){
            // A standalone label may be a single ideograph. Preserve legacy
            // labels, but never dispatch a narrow or changing run as glyphs.
            if(label.x!=null&&Date.now()-label.last<600)return;
            if(!label.ambiguous){
                text(label.source,null,true);
                if(label.record){label.record.pendingGlyph=false;checkDrawings=true;}
            }
            singleLabels.delete(bitmap);
        });
    }
    function intersects(a,b){return a.x<b.x+b.w&&b.x<a.x+a.w&&a.y<b.y+b.h&&b.y<a.y+a.h;}
    function forget(bitmap,area){
        var label=singleLabels.get(bitmap);
        if(label&&(!area||label.x>=area.x&&label.x<area.x+area.w&&label.y>=area.y&&label.y<area.y+area.h))singleLabels.delete(bitmap);
        for(var i=drawings.length-1;i>=0;i--){
            var d=drawings[i];if(d.bitmap===bitmap&&(!area||intersects(d,area))){drawingBytes-=d.bytes;drawings.splice(i,1);}
        }
    }
    function paintArea(name,args){
        if(name==="clear"||name==="destroy"||name==="resize"||name==="drawCircle"||name==="fillAll")return null;
        var b=name==="blt"||name==="bltImage",x=Number(args[b?5:0]),y=Number(args[b?6:1]);
        var w=Number(b?(args[7]==null?args[3]:args[7]):args[2]),h=Number(b?(args[8]==null?args[4]:args[8]):args[3]);
        if(!isFinite(x+y+w+h))return null;
        return {x:Math.min(x,x+w),y:Math.min(y,y+h),w:Math.abs(w),h:Math.abs(h)};
    }
    function drawArea(bitmap,args){
        var x=Number(args[1]),y=Number(args[2]),width=Number(args[3]),height=Number(args[4]);
        if(!isFinite(x+y)||!isFinite(height)||height<=0)return null;
        if(!(width>0))width=bitmap.width-x;
        var pad=Math.ceil((Number(bitmap.outlineWidth)||0)/2);
        var left=Math.max(0,Math.floor(x-pad)),top=Math.max(0,Math.floor(y-pad));
        var w=Math.min(bitmap.width,Math.ceil(x+width+pad))-left,h=Math.min(bitmap.height,Math.ceil(y+height+pad+Math.max(0,(Number(bitmap.fontSize)||0)-height)))-top;
        return w>0&&w<=2048&&h>0&&h<=256?{x:left,y:top,w:w,h:h}:null;
    }
    function captureLine(bitmap,original,args,source,menu){
        var area=drawArea(bitmap,args),ctx=bitmap._context;
        if(!area||!ctx||typeof ctx.getImageData!=="function"){forget(bitmap,area);return null;}
        for(var i=drawings.length-1;i>=0;i--){
            var old=drawings[i];
            if(old.bitmap!==bitmap||!intersects(old,area))continue;
            if(old.source===source&&old.menu===!!menu&&old.parts===undefined&&old.original===original&&old.x===area.x&&old.y===area.y&&old.w===area.w&&old.h===area.h&&
                old.args.length===args.length&&old.args.slice(1).every(function(v,j){return v===args[j+1];})&&styleKeys.every(function(k){return old.styles[k]===bitmap[k];}))return old;
            break;
        }
        forget(bitmap,area);
        var bytes=area.w*area.h*4;
        while(drawings.length&&(drawingBytes+bytes>16*1024*1024||drawings.length>=256))drawingBytes-=drawings.shift().bytes;
        try{
            var d={bitmap:bitmap,surfaceStamp:surfaceStamp(bitmap),original:original,args:args.slice(),source:source,menu:!!menu,shown:source,frame:g.Graphics&&typeof g.Graphics.frameCount==="number"?g.Graphics.frameCount:paintTick,passive:!enabled,
                x:area.x,y:area.y,w:area.w,h:area.h,bytes:bytes,image:ctx.getImageData(area.x,area.y,area.w,area.h),styles:{}};
            styleKeys.forEach(function(k){d.styles[k]=bitmap[k];});
            drawings.push(d);drawingBytes+=bytes;return d;
        }catch(_){return null;}
    }
    function visibleBitmaps(){
        var scene=g.SceneManager&&g.SceneManager._scene,seen=new Set(),result=new Set(),stack=scene?[scene]:[];
        while(stack.length&&seen.size<8192){
            var n=stack.pop();
            if(!n||seen.has(n)||n.visible===false||n.renderable===false||n.alpha===0)continue;
            seen.add(n);
            if(n.bitmap)result.add(n.bitmap);
            if(n.contents)result.add(n.contents);
            if(n.children)for(var i=0;i<n.children.length;i++)stack.push(n.children[i]);
        }
        return result;
    }
    function stateDrawing(original){return function(state){
        if(!state||state.drawing===false||state.rtl||!this.contents||this instanceof g.Window_Message||protectedWindow(this))return passthrough(original).apply(this,arguments);
        var previous=drawingState;drawingState={state:state,owner:this};
        try{return original.apply(this,arguments);}finally{drawingState=previous;}
    };}
    function captureStatePart(bitmap,original,args){
        var state=drawingState.state,source=state.text,piece=args[0];
        if(typeof source!=="string"||typeof piece!=="string"||!piece||!valid(source)||outputs[source]||/[\r\n\\\x00-\x1f]/.test(source))return;
        var record=states.get(state);
        if(record===false)return;
        if(!record){
            if(source.indexOf(piece)!==0||args[5]&&args[5]!=="left"){states.set(state,false);return;}
            var line=args.slice();line[0]=source;line[3]=bitmap.width-Number(args[1]);
            record=captureLine(bitmap,original,line,source);states.set(state,record||false);
            if(!record)return;
            record.parts="";record.paintCalls=[];record.lastX=-Infinity;text(source,drawingState.owner,true);
        }
        // The engine supplies the full string. Only replay it as one line when
        // the actual drawing preserved its order, baseline and style.
        if(drawings.indexOf(record)<0||record.bitmap!==bitmap||args[2]!==record.args[2]||Number(args[1])<=record.lastX||
            source.indexOf(record.parts+piece)!==0||styleKeys.some(function(k){return record.styles[k]!==bitmap[k];})){
            states.set(state,false);if(drawings.indexOf(record)>=0)forget(bitmap,record);return;
        }
        record.parts+=piece;record.lastX=Number(args[1]);record.paintCalls.push(args);
        if(record.parts===source)checkDrawings=true;
    }
    function activeMessage(){return g.SceneManager&&g.SceneManager._scene&&g.SceneManager._scene._messageWindow;}
    function fontKey(){return (enabled||fontIndependent())&&customFont?customFont.family():'';}
    function messageFont(font,family){
        var prefix=/^(.*?\b(?:\d+(?:\.\d+)?|\.\d+)px(?:\/[^\s]+)?\s+).+$/.exec(font);
        return prefix?prefix[1]+family:null;
    }
    function blockMessagePage(page){if(page){page.blocked=true;page.image=null;page.ops=[];page.calls=[];}}
    // NW.js shipped with older MV games predates Canvas.getTransform. Track
    // only contexts we witness being created by Bitmap, from their known
    // identity state. Existing/unowned contexts remain ineligible for replay.
    var legacyTransforms=typeof WeakMap==='function'?new WeakMap():null;
    function messageTransform(ctx){
        try{
            if(typeof ctx.getTransform==='function')return ctx.getTransform();
            var state=legacyTransforms&&legacyTransforms.get(ctx);
            if(!state||!state.matrix||state.identityLost||state.hooks.some(function(h){return ctx[h.name]!==h.wrapper;})||state.dimensions.some(function(d){var now=Object.getOwnPropertyDescriptor(ctx.canvas,d.name);return !now||now.set!==d.set||now.get!==d.get;}))return null;
            var m=state.matrix;return {a:m[0],b:m[1],c:m[2],d:m[3],e:m[4],f:m[5]};
        }catch(_){return null;}
    }
    function trackFreshCanvas(canvas){
        if(!legacyTransforms||!canvas||String(canvas.nodeName).toLowerCase()!=='canvas')return;
        var ctx=canvas.getContext('2d');
        if(!ctx||typeof ctx.getTransform==='function'||legacyTransforms.has(ctx))return;
        var state={matrix:[1,0,0,1,0,0],stack:[],hooks:[],dimensions:[]};legacyTransforms.set(ctx,state);
        function multiply(n){
            if(!state.matrix||n.some(function(v){return !isFinite(v);})){state.matrix=null;return;}
            var m=state.matrix;
            state.matrix=[m[0]*n[0]+m[2]*n[1],m[1]*n[0]+m[3]*n[1],m[0]*n[2]+m[2]*n[3],m[1]*n[2]+m[3]*n[3],m[0]*n[4]+m[2]*n[5]+m[4],m[1]*n[4]+m[3]*n[5]+m[5]];
            if(state.matrix.some(function(v){return !isFinite(v);}))state.matrix=null;
        }
        try{
            ['save','restore','setTransform','resetTransform','transform','translate','scale','rotate'].forEach(function(name){
                var original=ctx[name];if(typeof original!=='function'){if(name!=='resetTransform')throw Error('Missing canvas transform operation');return;}
                var wrapper=function(){
                    var value=original.apply(this,arguments);if(this!==ctx)return value;
                    var a=Array.prototype.slice.call(arguments).map(Number);
                    if(name==='save'){if(state.stack.length>=256){state.matrix=null;state.stack=[];}else state.stack.push(state.matrix&&state.matrix.slice());}
                    else if(name==='restore'){if(state.stack.length)state.matrix=state.stack.pop();}
                    else if(name==='resetTransform')state.matrix=[1,0,0,1,0,0];
                    else if(name==='setTransform')state.matrix=a.length===6&&a.every(isFinite)?a:null;
                    else if(name==='transform'){if(a.length!==6)state.matrix=null;else multiply(a);}
                    else if(name==='translate')multiply([1,0,0,1,a[0],a[1]]);
                    else if(name==='scale')multiply([a[0],0,0,a[1],0,0]);
                    else if(name==='rotate')multiply([Math.cos(a[0]),Math.sin(a[0]),-Math.sin(a[0]),Math.cos(a[0]),0,0]);
                    if(state.identityOnly&&(!state.matrix||state.matrix.some(function(v,i){return v!==(i===0||i===3?1:0);})))state.identityLost=true;
                    return value;
                };
                ctx[name]=wrapper;if(ctx[name]!==wrapper)throw Error('Read-only canvas transform');
                state.hooks.push({name:name,wrapper:wrapper});
            });
            ['width','height'].forEach(function(name){
                var owner=canvas,descriptor;
                while(owner&&!(descriptor=Object.getOwnPropertyDescriptor(owner,name)))owner=Object.getPrototypeOf(owner);
                // Old NW.js exposes canvas size as a writable DOM data property.
                // Resizing resets to identity. Its timing cannot affect an identity-only
                // context. Permanently opt out after any nonidentity transform on it.
                if(descriptor&&descriptor.writable&&Object.prototype.hasOwnProperty.call(descriptor,'value')){
                    state.identityOnly=true;return;
                }
                if(!descriptor||typeof descriptor.get!=='function'||typeof descriptor.set!=='function')throw Error('Unobservable canvas reset');
                var get=function(){return descriptor.get.call(this);},set=function(value){descriptor.set.call(this,value);state.matrix=[1,0,0,1,0,0];state.stack=[];};
                Object.defineProperty(canvas,name,{configurable:true,enumerable:descriptor.enumerable,get:get,set:set});
                state.dimensions.push({name:name,get:get,set:set});
            });
        }catch(_){state.matrix=null;}
    }
    function legacyBitmapCanvas(original){return function(){
        var doc=g.document,old=doc&&doc.createElement;
        if((!creatingMessageContents&&!enabled&&!fontIndependent())||!legacyTransforms||!doc||typeof old!=='function'||g.CanvasRenderingContext2D&&typeof g.CanvasRenderingContext2D.prototype.getTransform==='function')return original.apply(this,arguments);
        var create=function(){var element=old.apply(this,arguments);try{trackFreshCanvas(element);}catch(_){}return element;};
        try{doc.createElement=create;if(doc.createElement!==create)return original.apply(this,arguments);return original.apply(this,arguments);}
        finally{if(doc.createElement===create)doc.createElement=old;}
    };}
    function releaseMessageCanvas(){
        if(messageCanvas)messageCanvas.hooks.forEach(function(h){if(messageCanvas.ctx[h.name]===h.wrapper)messageCanvas.ctx[h.name]=h.original;});
        messageCanvas=null;
    }
    function saveMessageBase(page){
        if(page.image)return;
        if(!(page.width>0&&page.height>0)||page.width*page.height*4>8*1024*1024)throw Error('Message image limit');
        page.image=page.ctx.getImageData(0,0,page.width,page.height);
    }
    // Record only one ordinary IconSet cell drawn by the engine's own escape
    // handler. Other pictures, transforms and plugin effects still block replay.
    function withMessageIcon(original){return function(index,state){
        var page=messagePage,prior=messageIconScope;
        if(!page||page.blocked||page.owner!==this||this.contents!==page.bitmap||prior||!state||messageReplaying)
            return original.apply(this,arguments);
        var scope=messageIconScope={page:page,index:index,x:state.x,y:state.y,op:null};
        try{
            var result=original.apply(this,arguments);
            if(scope.op){
                var advance=state.x-scope.x;
                if(advance!==scope.op.args[7]+4||state.y!==scope.y)blockMessagePage(page);
                else scope.op.advance=advance;
            }
            return result;
        }finally{messageIconScope=prior;}
    };}
    function captureMessageIcon(page,scope,original,args){
        var ctx=page.ctx,m=messageTransform(ctx),n=scope.index,w=args[3],h=args[4],image=args[0];
        if(!m||m.a!==1||m.d!==1||m.b||m.c||m.e||m.f||scope.op||args.length!==9||
            !image||!Number.isInteger(n)||n<0||n>999999||!(w>0&&h>0&&w<=256&&h<=256)||
            args[1]!==n%16*w||args[2]!==Math.floor(n/16)*h||args[7]!==w||args[8]!==h||
            !(image.width>=args[1]+w&&image.height>=args[2]+h)||!isFinite(scope.x)||!isFinite(scope.y)||
            args[5]!==scope.x+2||!(args[6]>=scope.y&&args[6]-scope.y<=32)||
            ctx.globalCompositeOperation!=='source-over'||ctx.globalAlpha!==1)throw Error('Nonstandard message icon');
        // YEP may measure a word on an invisible row under the canvas.
        if(scope.y>=page.height)return null;
        if(scope.x<0||scope.y<0||args[5]+w>page.width||args[6]+h>page.height)throw Error('Clipped message icon');
        saveMessageBase(page);
        return scope.op={icon:n,x:scope.x,y:scope.y,top:args[6]-scope.y,original:original,
            args:Array.prototype.slice.call(args),matrix:[1,0,0,1,0,0],
            styles:{globalAlpha:1,globalCompositeOperation:'source-over'}};
    }
    function matchingIcons(page,parsed){
        var expected=parsed.runs.filter(function(part){return part.icon!==undefined;});
        var icons=page.ops.filter(function(op){return op.icon!==undefined;});
        if(icons.length!==expected.length||icons.some(function(op,i){
            return op.icon!==expected[i].icon||!op.advance||op.args[0].width<op.args[1]+op.args[3]||op.args[0].height<op.args[2]+op.args[4];
        }))return null;
        return icons;
    }
    function replayMessageOp(ctx,op,family){
        ctx.save();
        try{
            Object.keys(op.styles).forEach(function(name){ctx[name]=op.styles[name];});
            if(op.icon===undefined)ctx.font=family?messageFont(op.styles.font,JSON.stringify(family)):op.nativeFont;
            ctx.setTransform.apply(ctx,op.matrix);op.original.apply(ctx,op.args);
        }finally{ctx.restore();}
    }
    function watchMessageCanvas(page){
        var ctx=page.bitmap&&page.bitmap._context;
        if(messageCanvas&&messageCanvas.ctx===ctx)return;
        releaseMessageCanvas();
        if(!ctx||!messageTransform(ctx)||typeof ctx.setTransform!=='function'||typeof ctx.getImageData!=='function'||typeof ctx.putImageData!=='function'){blockMessagePage(page);return;}
        var watch={ctx:ctx,hooks:[]};messageCanvas=watch;
        ['fillText','strokeText','clearRect','fillRect','strokeRect','drawImage','putImageData','fill','stroke','clip','reset'].forEach(function(name){
            var original=ctx[name];if(typeof original!=='function')return;
            var wrapper=function(){
                if(messageReplaying)return original.apply(this,arguments);
                var current=messagePage,scope=messageDrawScope,op=null;
                if(current&&current.ctx===this){
                    if(current.pausePaint)restorePausePaint(current);
                    if((name==='fillText'||name==='strokeText')&&scope&&scope.page===current&&!current.blocked){
                        try{
                            var transform=messageTransform(this),styles={};
                            if(!transform)throw Error('Unknown message transform');
                            ['font','fillStyle','strokeStyle','globalAlpha','globalCompositeOperation','lineWidth','lineJoin','miterLimit','textAlign','textBaseline','direction','shadowBlur','shadowColor','shadowOffsetX','shadowOffsetY','filter','fontKerning','fontStretch','fontVariantCaps','letterSpacing','wordSpacing','textRendering'].forEach(function(key){if(key in this)styles[key]=this[key];},this);
                            var args=Array.prototype.slice.call(arguments),nativeFont=messageFont(styles.font,scope.nativeFamily);
                            if(!nativeFont||args.length<3||typeof args[0]!=='string'||!isFinite(Number(args[1]))||!isFinite(Number(args[2])))throw Error('Unsupported message draw');
                            op={original:original,args:args,styles:styles,nativeFont:nativeFont,matrix:[transform.a,transform.b,transform.c,transform.d,transform.e,transform.f]};
                            if(op.matrix.some(function(n){return !isFinite(n);}))throw Error('Invalid message transform');
                        }catch(_){blockMessagePage(current);}
                    }else if(name==='drawImage'&&messageIconScope&&messageIconScope.page===current&&!current.blocked){
                        try{op=captureMessageIcon(current,messageIconScope,original,arguments);}
                        catch(_){blockMessagePage(current);}
                    }else if(name==='clip'||current.ops.length)blockMessagePage(current);
                    else current.image=null;
                }
                var value;
                try{value=original.apply(this,arguments);}catch(error){blockMessagePage(current);throw error;}
                if(op&&!current.blocked){
                    if(op.icon===undefined)current.characters+=op.args[0].length;
                    if(current.ops.length>=2048||current.characters>32768)blockMessagePage(current);else current.ops.push(op);
                }
                return value;
            };
            try{ctx[name]=wrapper;if(ctx[name]!==wrapper)throw Error('Read-only canvas');watch.hooks.push({name:name,original:original,wrapper:wrapper});}
            catch(_){blockMessagePage(page);}
        });
    }
    function resetMessagePage(message){
        if(!message||message!==activeMessage()||!message.contents)return;
        restorePausePaint(messagePage);
        var bitmap=message.contents;
        messagePage={owner:message,presentation:message._fusionPresentation,bitmap:bitmap,ctx:bitmap._context,width:bitmap.width,height:bitmap.height,image:null,ops:[],calls:[],characters:0,blocked:false,fontKey:fontKey(),painted:message._fusionShownText};
        watchMessageCanvas(messagePage);
    }
    function captureMessageDraw(bitmap,original,args){
        var page=messagePage,previous=messageDrawScope;
        // A plugin may alias an already wrapped Bitmap.drawText. Keep one logical draw
        // while the outer call records all native fill and outline operations.
        if(page&&previous&&previous.page===page)return original.apply(bitmap,args);
        if(!page||page.owner!==activeMessage()||page.bitmap!==bitmap||page.owner.contents!==bitmap||page.ctx!==bitmap._context)return original.apply(bitmap,args);
        if(page.pausePaint)restorePausePaint(page);
        // The current original page also needs a bounded paint journal so a
        // font chosen before translation can redraw without restarting reveal.
        // This records Canvas operations only, never translation input/cache.
        if(page.blocked)return original.apply(bitmap,args);
        if(page.width!==bitmap.width||page.height!==bitmap.height||!messageCanvas||messageCanvas.hooks.some(function(h){return page.ctx[h.name]!==h.wrapper;})){blockMessagePage(page);return original.apply(bitmap,args);}
        try{
            saveMessageBase(page);
            messageDrawScope={page:page,nativeFamily:String(bitmap.fontFace||'sans-serif')};
            if(!messageReplaying&&args[0]!==""&&page.calls.length<2048){
                var style={};['fontFace','fontSize','fontBold','fontItalic','textColor','outlineColor','outlineWidth','paintOpacity'].forEach(function(k){style[k]=bitmap[k];});
                var transform=args[2]>=bitmap.height?messageTransform(page.ctx):null;
                var wrapMeasurement=!!(transform&&transform.a===1&&transform.d===1&&!transform.b&&!transform.c&&!transform.e&&!transform.f);
                page.calls.push({args:Array.prototype.slice.call(args),style:style,original:original,wrapMeasurement:wrapMeasurement});
            }
        }catch(_){blockMessagePage(page);}
        try{return original.apply(bitmap,args);}finally{messageDrawScope=previous;}
    }
    // Late translations are drawn in one pass. Keep opening brackets with
    // the following character and closing punctuation with its previous
    // character, just as on the engine's typewriter path. Preserve all
    // authored breaks and spaces; a layout helper may not rewrite text.
    function repaintUnits(text,bitmap,width){
        var out=[];
        text.split("\n").forEach(function(row,i){
            if(i)out.push("\n");
            var pos=0;
            paintUnits(row).forEach(function(unit){
                var before=unit.before,word=unit.text;
                if(before)out.push(before);
                pos+=before.length+word.length;
                if(word.length>1&&bitmap.measureTextWidth(word)>width){
                    glyphArray(word).forEach(function(ch){out.push(ch);});
                }else if(word)out.push(word);
            });
            if(pos<row.length)out.push(row.slice(pos));
        });
        return out.join("")===text?out:glyphArray(text);
    }
    function repaintMessageText(message,wanted,preview){
        var page=messagePage;
        // Never call startMessage/updateMessage here: that would replay waits,
        // name-box effects, choices and plugin callbacks. Require a complete
        // journal for the whole page or the verified paused segment.
        if(!preview)message._fusionTextRedrawPending=true;
        if((!preview&&waitingForReveal(message))||!page||page.owner!==message||page.bitmap!==message.contents||page.blocked||!page.image||!page.calls.length)return false;
        if(page.ctx!==page.bitmap._context||page.presentation!==message._fusionPresentation)return false;
        if(page.width!==page.bitmap.width||page.height!==page.bitmap.height||!messageTransform(page.ctx)||!messageCanvas||messageCanvas.hooks.some(function(h){return page.ctx[h.name]!==h.wrapper;}))return false;
        if(page.original&&page.original.text===wanted){
            messageReplaying=true;
            try{page.ctx.putImageData(page.original.image,0,0);page.calls=page.original.calls;page.ops=page.original.ops;page.painted=wanted;page.fontKey=page.original.fontKey;message._fusionShownText=wanted;message._fusionTextRedrawPending=false;if(page.bitmap._setDirty)page.bitmap._setDirty();else if(page.bitmap._baseTexture&&page.bitmap._baseTexture.update)page.bitmap._baseTexture.update();return true;}
            catch(_){return false;}finally{messageReplaying=false;}
        }
        var before=messageRuns(page.painted),after=messageRuns(wanted),calls=page.calls,first=calls[0];
        if(!before||!after||!after.runs.length||before.controls!==after.controls)return false;
        var icons=matchingIcons(page,before),iconIndex=0;
        if(!icons||!matchingIcons(page,after))return false;
        if(calls.some(function(c){return c.wrapMeasurement;})){
            // Wrap and alignment plugins measure by painting below the contents.
            // Keep its native paint journal for fonts and restoration. Only the
            // on-screen glyphs belong to the sentence used to lay out a translation.
            calls=calls.filter(function(c){return !c.wrapMeasurement;});
            if(!calls.length)return false;
            first=calls[0];
        }
        var seen=calls.map(function(c){return c.args[0];}).join('');
        var source=before.runs.map(function(t){return t.text;}).join('');
        // Word-wrap plugins may insert a break or discard the space at a wrapped boundary.
        var separators=before.wrapped?/\s/g:/\n/g;
        if(seen.replace(separators,'')!==source.replace(separators,''))return false;
        var keys=Object.keys(first.style);
        if(calls.some(function(c){return keys.some(function(k){return (k!=='textColor'||!before.colored)&&first.style[k]!==c.style[k];})||
            (c.args[5]&&c.args[5]!=='left')||c.args.slice(1,5).some(function(x){return !isFinite(Number(x));})||c.args[4]!==first.args[4];}))return false;
        var anchors=before.wrapped?calls.filter(function(c){return /\S/.test(c.args[0]);}):calls;
        if(!anchors.length)return false;
        var bitmap=page.bitmap,x=Math.min.apply(null,anchors.map(function(c){return c.args[1];})),y=Math.min.apply(null,anchors.map(function(c){return c.args[2];}));
        icons.forEach(function(icon){x=Math.min(x,icon.x);y=Math.min(y,icon.y);});
        if(before.centered)x=2;
        var height=first.args[4],width=bitmap.width-x-4,maxLines=Math.floor((bitmap.height-y)/height),saved={},image,oldOps=page.ops,oldCalls=page.calls;
        if(!(height>0&&width>0&&maxLines>0)||typeof bitmap.measureTextWidth!=='function')return false;
        keys.forEach(function(k){saved[k]=bitmap[k];bitmap[k]=first.style[k];});
        try{
            var spans=[],row=0,offset=0,span=null;
            for(var i=0;i<after.runs.length;i++){
                var run=after.runs[i];
                if(run.icon!==undefined){
                    var icon=icons[iconIndex++];
                    if(icon.advance>width||icon.args[8]>height)return false;
                    if(offset+icon.advance>width){row++;offset=0;}
                    if(row>=maxLines)return false;
                    spans.push({icon:icon,x:offset,row:row});
                    offset+=icon.advance;span=null;
                    continue;
                }
                var ink=after.colored?paintColor(message,run.color):first.style.textColor;
                if(!ink)return false;
                var glyphs=repaintUnits(run.text,bitmap,width);
                for(var k=0;k<glyphs.length;k++){
                    var glyph=glyphs[k];
                    if(glyph==='\n'){row++;offset=0;span=null;continue;}
                    if(!span||span.color!==ink){span={text:'',x:offset,row:row,color:ink};spans.push(span);}
                    var next=bitmap.measureTextWidth(span.text+glyph);
                    if(span.x+next>width){
                        row++;if(row>=maxLines)return false;
                        span={text:'',x:0,row:row,color:ink};spans.push(span);next=bitmap.measureTextWidth(glyph);
                    }
                    if(row>=maxLines||!isFinite(next)||next>width)return false;
                    span.text+=glyph;offset=span.x+next;
                }
            }
            if(before.centered){
                var widths=[];
                spans.forEach(function(part){widths[part.row]=part.x+(part.icon?part.icon.advance:bitmap.measureTextWidth(part.text));});
                spans.forEach(function(part){part.x+=(width-widths[part.row])/2;});
            }
            image=page.ctx.getImageData(0,0,page.width,page.height);
            if(!page.original)page.original={text:page.painted,image:image,calls:page.calls,ops:oldOps,fontKey:page.fontKey};
            messageReplaying=true;page.ctx.putImageData(page.image,0,0);messageReplaying=false;
            page.calls=[];page.ops=[];page.characters=0;
            spans.forEach(function(part){
                if(part.icon){
                    var op=Object.assign({},part.icon,{x:x+part.x,y:y+part.row*height,args:part.icon.args.slice()});
                    // MV uses a fixed two-pixel inset even for 32-pixel text rows.
                    // Keep the full cell without clipping it into the next line.
                    op.args[5]=op.x+2;op.args[6]=op.y+Math.min(op.top,height-op.args[8]);
                    messageReplaying=true;
                    try{replayMessageOp(page.ctx,op);page.ops.push(op);}
                    finally{messageReplaying=false;}
                    return;
                }
                if(!part.text)return;
                bitmap.textColor=part.color;
                captureMessageDraw(bitmap,first.original,[part.text,x+part.x,y+part.row*height,width-part.x,height,'left']);
            });
            page.painted=wanted;page.fontKey=fontKey();
            if(!preview){message._fusionShownText=wanted;message._fusionTextRedrawPending=false;}
            if(bitmap._setDirty)bitmap._setDirty();else if(bitmap._baseTexture&&bitmap._baseTexture.update)bitmap._baseTexture.update();
            return true;
        }catch(_){page.calls=oldCalls;page.ops=oldOps;if(image)try{messageReplaying=true;page.ctx.putImageData(image,0,0);}catch(ignore){}return false;}
        finally{messageReplaying=false;Object.keys(saved).forEach(function(k){bitmap[k]=saved[k];});}
    }
    function repaintMessageFont(){
        var message=activeMessage(),page=messagePage,key=fontKey();
        messageFontResult={messageRedrawPending:false,messageRedrawn:false};
        if(!message||!g.$gameMessage||!g.$gameMessage.isBusy())return;
        if(!page||page.owner!==message||page.bitmap!==message.contents||page.ctx!==message.contents._context||page.width!==page.bitmap.width||page.height!==page.bitmap.height||page.blocked){messageFontResult.messageRedrawPending=true;return;}
        if(page.fontKey===key)return;
        restorePausePaint(page);
        if(!page.image||!page.ops.length||!messageCanvas||messageCanvas.hooks.some(function(h){return page.ctx[h.name]!==h.wrapper;})){messageFontResult.messageRedrawPending=true;return;}
        var ctx=page.ctx,before;
        try{before=ctx.getImageData(0,0,page.width,page.height);}catch(_){messageFontResult.messageRedrawPending=true;return;}
        messageReplaying=true;
        try{
            ctx.putImageData(page.image,0,0);
            page.ops.forEach(function(op){replayMessageOp(ctx,op,key);});
            if(page.bitmap._setDirty)page.bitmap._setDirty();else if(page.bitmap._baseTexture&&page.bitmap._baseTexture.update)page.bitmap._baseTexture.update();
            page.fontKey=key;messageFontResult.messageRedrawn=true;
        }catch(error){
            try{ctx.putImageData(before,0,0);if(page.bitmap._setDirty)page.bitmap._setDirty();else if(page.bitmap._baseTexture&&page.bitmap._baseTexture.update)page.bitmap._baseTexture.update();}catch(_){}
            throw error;
        }finally{messageReplaying=false;}
    }
    function bitmapHooks(){
        if(!g.Bitmap)return;
        wrap(g.Bitmap.prototype,"_createCanvas",legacyBitmapCanvas);
        // Both drawing and width measurement use this engine helper. Override
        // only for the call, retaining size, outline and the bitmap's own face.
        wrap(g.Bitmap.prototype,"_makeFontNameText",function(original){return function(){
            var family=fontKey(),old=this.fontFace;
            if(!family)return original.apply(this,arguments);
            try{this.fontFace=family;return original.apply(this,arguments);}finally{this.fontFace=old;}
        };});
        ["clear","clearRect","blt","bltImage","fillRect","fillAll","strokeRect","drawCircle","gradientFillRect","destroy","resize"].forEach(function(name){
            wrap(g.Bitmap.prototype,name,function(original){return function(){
                if(!replaying){var area=paintArea(name,arguments);customMutation(this,area);forget(this,area);if(name==="destroy"||name==="resize")rowHistory.delete(this);}
                if(!messageReplaying&&messagePage&&messagePage.bitmap===this){
                    if(name==="clear")resetMessagePage(messagePage.owner);
                    else if(name==="destroy")blockMessagePage(messagePage);
                }
                return original.apply(this,arguments);
            };});
        });
        wrap(g.Bitmap.prototype,"drawText",function(original){return function(value){
            if(replaying||messagePage&&messagePage.bitmap===this||enabled&&revealingFragment(value,"rpg.Bitmap.drawText"))return captureMessageDraw(this,original,arguments);
            if(enabled&&!displayDepth&&tableToken(value)){
                var label=tableText(value);
                if(tableToken(label))return original.apply(this,arguments);
                value=label;
            }
            if(enabled&&typeof value==="string"&&value.length>1&&exactStartup[value]!==undefined&&
                !reportedDisplays.has(value)&&!displayObservations.has(value)&&surfaceStamp(this))recordDisplay(value);
            if(localizedPlainOwner&&enabled&&!replaying&&!localizationWrapper(value)){
                var finalArgs=Array.prototype.slice.call(arguments);finalArgs[0]=text(value,localizedPlainOwner,true);
                return captureMessageDraw(this,original,finalArgs);
            }
            var args=Array.prototype.slice.call(arguments);args[0]=value;
            if(((windowLine&&windowLine.bitmap===this)||!displayDepth&&(!drawingState||
                drawingState.owner.contents===this&&safePlain(String(drawingState.state.text).replace(/[\r\n]/g," ")))) && collectPaint(this,original,args))return;
            if(Number(args[2])>=this.height||Number(args[2])+Number(args[4])<=0)return original.apply(this,args);
            if(paintBatches.has(this))flushPaints(this);
            if(activeBlocks.length)trimBlocks(this,drawArea(this,args));
            if(drawingState&&drawingState.owner.contents===this){
                captureStatePart(this,original,args);return captureMessageDraw(this,original,args);
            }
            if(displayDepth){
                if(plainWindowDraw&&plainWindowDraw.owner.contents===this&&value===plainWindowDraw.shown&&valid(plainWindowDraw.raw)){
                    var line=captureLine(this,original,args,plainWindowDraw.raw,menuWindow(plainWindowDraw.owner));
                    if(line)line.shown=value;
                }
                return captureMessageDraw(this,original,args);
            }
            // Isolated glyph calls carry no reliable source sentence or order.
            if(!valid(value)||glyphArray(String(value).trim()).length<2||outputs[value]){
                singleDraw(this,original,args);
                return captureMessageDraw(this,original,args);
            }
            var wanted=text(value,null,true,"rpg.Bitmap.drawText"),record=captureLine(this,original,args,value);
            args[0]=wanted;var result=captureMessageDraw(this,original,args);
            if(record)record.shown=wanted;
            return result;
        };});
    }
    var wrapSegmenter;
    function messageRun(state){
        var value=state.text,index=state.index;
        if(!state._fusionRunWidths || state._fusionRunSource!==value){
            var pieces=[],map=Object.create(null);
            if(wrapSegmenter===undefined){
                try{wrapSegmenter=typeof Intl!=="undefined" && Intl.Segmenter ? new Intl.Segmenter("zh",{granularity:"word"}) : null;}catch(_){wrapSegmenter=null;}
            }
            if(wrapSegmenter&&typeof Array.from==="function"){
                Array.from(wrapSegmenter.segment(value)).forEach(function(p){pieces.push({at:p.index,text:p.segment});});
            }else{
                // Older NW.js has no word segmenter. An unbroken Chinese
                // paragraph still has legal CJK break points. Keep marks
                // and surrogate pairs on their base characters.
                var tokens=/[A-Za-z0-9]+(?:[.'’,-][A-Za-z0-9]+)*|(?:[\uD800-\uDBFF][\uDC00-\uDFFF]|[々\u3040-\u30ff\u3400-\u9fff\uf900-\ufaff])[\u3099\u309a\ufe00-\ufe0f]*|[^\x00-\x7f々\u3040-\u30ff\u3400-\u9fff\ud800-\udfff\uf900-\ufaff，。！？、；：（）「」『』【】《》“”‘’…]+|[\s\S]/g,m;
                while((m=tokens.exec(value)))pieces.push({at:m.index,text:m[0]});
            }
            var closing=/^[，。！？、；：）」』】》〉”’…,.!?;:)\]}]+$/, opening=/[（「『【《〈“‘(\[{]$/;
            var group=null;
            function flush(){if(group && !/^\s+$/.test(group.text))map[group.at]=group.text;group=null;}
            pieces.forEach(function(p){
                if(/[\x00-\x1f]/.test(p.text)){flush();return;}
                if(group && (closing.test(p.text)||opening.test(group.text))){group.text+=p.text;return;}
                flush();group={at:p.at,text:p.text};
            });flush();
            state._fusionRunWidths=map;state._fusionRunSource=value;
        }
        return state._fusionRunWidths[index];
    }
    function wrapMessageCharacter(original){return function(state){
        // Engines and plugins commonly wrap only at ASCII spaces. Chinese
        // dialogue needs a boundary check before both static and animated glyphs.
        if(enabled&&state&&this._fusionShownText!==this._fusionOriginal&&!this._checkWordWrapMode){
            var ch=state.text.charAt(state.index),left=Number(state.left||0),limit=this.contents&&this.contents.width;
            if(ch&&ch!=="\x1b"&&ch!=="\n"&&ch!=="\f"&&state.x>left&&typeof this.textWidth==="function"){
                if(typeof this.wordwrapWidth==="function")limit=this.wordwrapWidth();
                var run=messageRun(state),width=run?this.textWidth(run):0;
                if(run&&limit>left&&isFinite(width)&&state.x+width>limit){
                    var index=state.index;this.processNewLine(state);state.index=index;
                    // Stock MV processNewLine consumes a newline; this one was
                    // inserted before a character, so leave that character pending.
                    return;
                }
            }
        }
        return original.apply(this,arguments);
    };}
    function wrapBufferedMessage(original){return function(state){
        // Stock MZ accumulates glyphs in a buffer before drawing. Account for the buffer with the actual game font.
        if(enabled && state && state.drawing && !state.rtl && typeof state.buffer==="string" &&
            this._fusionShownText && this._fusionShownText!==this._fusionOriginal && !this._checkWordWrapMode){
            var ch=state.text.charAt(state.index), left=state.startX||0, limit=this.contents && this.contents.width;
            var run=ch && ch.charCodeAt(0)>=32 ? messageRun(state) : null;
            if(run && limit>left && this.textWidth(state.buffer+run)+state.x>limit &&
                (state.x>left || this.textWidth(state.buffer)>0)){
                this.flushTextState(state);this.processNewLine(state);
            }
        }
        return original.apply(this,arguments);
    };}
    function redraw(guard){
        if(guard)ownerFrame=-1;
        replaying=true;
        try{var visible=null;drawings.forEach(function(d){
            if(d.pendingGlyph||d.parts!==undefined&&d.parts!==d.source||guard&&!sameSurface(d.bitmap,d.surfaceStamp))return;
            // A second redraw (including a font update) must use the same
            // display context as the original paint, never a dialogue cache.
            var local=enabled&&d.menu?controlLabel(d.source,true):undefined;
            if(d.passive){
                if(!enabled)return;
                if(!visible)visible=visibleBitmaps();
                if(!visible.has(d.bitmap))return;
                if(local===undefined)text(d.source,null,true);
                d.passive=false;
            }
            var replacement=local!==undefined?local:enabled?translated(d.source):undefined;
            var wanted=replacement===undefined?d.source:replacement;
            var desiredFont=fontKey();
            if(d.shown===wanted&&(d.fontKey||'')===desiredFont||!d.bitmap._context)return;
            var current={};try{
                Object.keys(d.styles).forEach(function(key){current[key]=d.bitmap[key];d.bitmap[key]=d.styles[key];});
                d.bitmap._context.putImageData(d.image,d.x,d.y);
                if(d.paintCalls&&wanted===d.source)d.paintCalls.forEach(function(call){d.original.apply(d.bitmap,call);});
                else{var args=d.args.slice();args[0]=wanted;d.original.apply(d.bitmap,args);}
                d.shown=wanted;d.fontKey=desiredFont;
                if(d.bitmap._setDirty)d.bitmap._setDirty();else if(d.bitmap._baseTexture&&d.bitmap._baseTexture.update)d.bitmap._baseTexture.update();
            }catch(_){}finally{Object.keys(current).forEach(function(key){d.bitmap[key]=current[key];});}
        });}finally{replaying=false;}
    }
    // Some title menus hide Window_TitleCommand and show its commands as
    // paired sprite frames. Only use an exact, ordered command-to-sheet mapping.
    // Neither the shared images nor the command list may be mutated.
    var titleSheets=[],titleOwner=null,titleDelay=0,titleSources=new WeakMap();
    function titleBitmap(sprite,bitmap){
        var f=sprite._frame,x=f.x,y=f.y,w=f.width,h=f.height;
        sprite.bitmap=bitmap;
        sprite.setFrame(x,y,w,h);
    }
    function restoreTitles(){
        titleSheets.forEach(function(item){
            if(item&&item.sprite.bitmap===item.local&&item.sprite._frame){
                try{titleBitmap(item.sprite,item.source);}catch(_){}
            }
        });
        titleSheets=[];titleOwner=null;titleDelay=0;
    }
    function titleCaption(value,width,height){
        var bitmap=new g.Bitmap(width,height),row=height/2;
        bitmap.fontFace=fontKey()||"Segoe UI, sans-serif";
        bitmap.fontBold=true;bitmap.fontItalic=false;
        bitmap.fontSize=Math.floor(row*0.68);
        var margin=Math.ceil(row*0.11),space=width-2*margin;
        displayDepth++;
        try{
            var measure=bitmap.measureTextWidth(value);
            if(!isFinite(measure)||measure<=0||measure>space*4)return null;
            if(measure>space){
                bitmap.fontSize=Math.floor(bitmap.fontSize*space/measure);
                if(bitmap.fontSize<12||bitmap.measureTextWidth(value)>space)return null;
            }
            bitmap.textColor="#ff7664";
            bitmap.outlineColor="#f5fdff";
            bitmap.outlineWidth=Math.ceil(row*0.16);
            bitmap.drawText(value,margin,0,space,row,"center");
            bitmap.outlineColor="#10152c";
            bitmap.outlineWidth=Math.max(2,Math.round(row*0.1));
            bitmap.drawText(value,margin,0,space,row,"center");
            bitmap.textColor="#f4f7ff";
            bitmap.drawText(value,margin,row,space,row,"center");
        }finally{displayDepth--;}
        return bitmap;
    }
    function syncTitleCommands(scene){
        if(scene!==titleOwner&&titleOwner)restoreTitles();
        if(!enabled||!scene||typeof g.Scene_Title!=="function"||!(scene instanceof g.Scene_Title)||
            typeof scene.comSprite!=="function"||
            typeof g.Bitmap!=="function"){
            if(titleOwner)restoreTitles();
            return;
        }
        var win=scene._commandWindow,items=win&&win._list,buttons=scene._com_sprites,pictures=scene._com_pictures;
        // The newer paired-button layout stores each image on its sprite and
        // moves the command window off screen instead of hiding it. Only a
        // sprite bound to this exact window AND list index owns that command.
        var direct=typeof scene.updatePicCommands==="function"&&Array.isArray(scene._TpictureCom)&&
            !buttons&&!pictures;
        if(direct)buttons=scene._TpictureCom;
        var hidden=win&&(win.visible===false||direct&&Number.isFinite(win.x)&&Number.isFinite(win.width)&&
            win.width>0&&win.x+win.width<=0);
        if(!hidden||!Array.isArray(items)||!Array.isArray(buttons)||!items.length||items.length>24||
            buttons.length!==items.length||(!direct&&(typeof scene.updatePictureCommands!=="function"||
            !Array.isArray(pictures)||pictures.length!==items.length))){
            if(titleOwner)restoreTitles();
            return;
        }
        if(titleOwner&&titleDelay>0){titleDelay--;return;}
        if(direct){
            pictures=[];
            for(var pos=0;pos<buttons.length;pos++){
                var b=buttons[pos],previous=titleSheets[pos],bound=b&&titleSources.get(b);
                if(!b||b._data!==win||b._index!==pos||typeof b.setFrameIndex!=="function"||
                    !b._frame||b._cw!==b._frame.width||b._ch!==b._frame.height||
                    bound&&b.bitmap!==bound&&!(previous&&previous.sprite===b&&b.bitmap===previous.local)){
                    if(titleOwner)restoreTitles();
                    return;
                }
                pictures.push(bound||b.bitmap);
            }
        }
        var i,sprite,source,old,name,frame,total=0;
        for(i=0;i<titleSheets.length;i++){
            old=titleSheets[i];
            if(old&&(old.sprite!==buttons[i]||old.source!==pictures[i]||
                old.local.width!==old.source.width||old.local.height!==old.source.height)){
                restoreTitles();break;
            }
        }
        for(i=0;i<items.length;i++){
            sprite=buttons[i];source=pictures[i];old=titleSheets[i];frame=sprite&&sprite._frame;
            if(!items[i]||typeof items[i].name!=="string"||!sprite||!source||!frame||buttons.indexOf(sprite)!==i||
                typeof sprite.setFrame!=="function"||typeof source.isReady!=="function"||!source.isReady()||
                (sprite.bitmap!==source&&!(old&&old.sprite===sprite&&old.source===source&&sprite.bitmap===old.local))||
                !Number.isInteger(frame.width)||!Number.isInteger(frame.height)||
                frame.x!==0||(frame.y!==0&&frame.y!==frame.height)||frame.width!==source.width||
                frame.height*2!==source.height||frame.width<frame.height||frame.height<16||frame.width>2048||
                frame.height>256||(total+=source.width*source.height)>4194304){
                if(titleOwner)restoreTitles();
                return;
            }
        }
        titleOwner=scene;titleDelay=10;
        for(i=0;i<items.length;i++){
            sprite=buttons[i];source=pictures[i];name=items[i].name;old=titleSheets[i];
            if(direct)titleSources.set(sprite,source);
            var label=name;
            if(valid(name)&&name.length<128&&!/[\\\x1b<>\r\n]/.test(name)){
                var menu=controlLabel(name,true);
                label=menu!==undefined?menu:commandLabel(name,null);
            }
            if(!valid(label)||label.length>160||/[\\\x1b<>\r\n]/.test(label)||label===name){
                if(old&&old.sprite===sprite&&sprite.bitmap===old.local)titleBitmap(sprite,source);
                titleSheets[i]=null;continue;
            }
            var family=fontKey();
            if(!old||old.sprite!==sprite||old.source!==source||old.label!==label||old.family!==family){
                var local=titleCaption(label,source.width,source.height);
                if(!local){
                    if(old&&old.sprite===sprite&&sprite.bitmap===old.local)titleBitmap(sprite,source);
                    titleSheets[i]=null;continue;
                }
                old=titleSheets[i]={sprite:sprite,source:source,local:local,label:label,family:family};
            }
            if(sprite.bitmap!==old.local)titleBitmap(sprite,old.local);
        }
    }
    function paintTitleCommands(){
        try{syncTitleCommands(g.SceneManager&&g.SceneManager._scene);}catch(_){restoreTitles();}
    }
    // DTextPicture draws to a temporary bitmap, often one glyph at a time.
    // Work on the render descriptor only. Game_Picture and save data stay original.
    var dynamicPictures=new WeakMap();
    function pictureText(value){
        if(!enabled||typeof value!=="string"||value.length>12000)return value;
        var parts=value.split(/((?:\\|\x1b)(?:[A-Za-z]+(?:\[[^\]\r\n]{0,120}\])?|[{}.!|><^$\\])|[\r\n]+)/g);
        if(parts.length>257)return value;
        for(var i=0;i<parts.length;i+=2){
            var original=parts[i],label=original.trim();
            if(!valid(label)||/[\\\x1b\/]/.test(label)||label.length>6000)continue;
            var result=text(label,null,false,"rpg.pictureText");
            if(result!==label&&compatible(label,result)&&!/[\\\x1b\r\n]/.test(result)){
                var at=original.indexOf(label);
                parts[i]=original.slice(0,at)+result+original.slice(at+label.length);
            }
        }
        return parts.join("");
    }
    function drawPicture(original){return function(){
        var info=this.dTextInfo;
        if(!info||typeof info.value!=="string")return original.apply(this,arguments);
        var shown=pictureText(info.value),copy=null;
        if(shown!==info.value){
            copy=Object.create(info);Object.defineProperty(copy,"value",{value:shown,writable:true,enumerable:true,configurable:true});
            this.dTextInfo=copy;
        }
        try{
            var answer=original.apply(this,arguments);
            dynamicPictures.set(this,{info:info,source:info.value,shown:shown,bitmap:this.bitmap});
            return answer;
        }finally{if(copy&&this.dTextInfo===copy)this.dTextInfo=info;}
    };}
    // The standard MZ TextPicture plugin sizes its bitmap in a temporary
    // Window_Base before drawTextEx. A late edit must remeasure, otherwise a
    // longer translation is clipped to the original glyph width. Keep the
    // source on Game_Picture and let the plugin own the bitmap lifecycle.
    var measuringPicture=null,mzPictureFrames=new WeakMap();
    function mzPictureText(value){
        if(!enabled||!valid(value))return value;
        var out=text(value,null,false,"rpg.mzTextPicture");
        return out!==value&&compatible(value,out)?out:value;
    }
    function measurePictureText(original){return function(value){
        if(!measuringPicture||measuringPicture.source!==value)return original.apply(this,arguments);
        var state=measuringPicture,args=Array.prototype.slice.call(arguments);
        if(!state.window){state.window=this;state.display=mzPictureText(value);}
        if(state.window===this)args[0]=state.display;
        return original.apply(this,args);
    };}
    function updatePictureText(original){return function(){
        var picture=typeof this.picture==="function"&&this.picture(),source=picture&&picture.mzkp_text;
        if(typeof source!=="string"||!source||source.length>6000||
            (this.mzkp_text===source&&!picture.mzkp_textChanged))return original.apply(this,arguments);
        var previous=measuringPicture,state={source:source,display:source},answer;
        measuringPicture=state;
        try{answer=original.apply(this,arguments);}finally{measuringPicture=previous;}
        if(state.window&&this.bitmap&&this.bitmap.mzkp_isTextPicture===true&&this.mzkp_text===source)
            mzPictureFrames.set(this,{picture:picture,source:source,display:state.display,bitmap:this.bitmap});
        return answer;
    };}
    function refreshMzPicture(sprite){
        if(!sprite||!sprite.bitmap||sprite.bitmap.mzkp_isTextPicture!==true||typeof sprite.picture!=="function"||
            typeof sprite.updateBitmap!=="function"||sprite.updateBitmap._fusionHookOwner!==hookOwner)return;
        var model=sprite.picture(),source=model&&model.mzkp_text;
        if(!source||model.mzkp_textChanged||sprite.mzkp_text!==source)return;
        var frame=mzPictureFrames.get(sprite);
        if(frame&&(frame.picture!==model||frame.bitmap!==sprite.bitmap||frame.source!==source))return;
        if(mzPictureText(source)!==(frame?frame.display:source)){
            // Invalidate only the sprite's render cache. No model flag, save
            // state or on-screen object is overwritten by the late reply.
            sprite.mzkp_text=null;
        }
    }
    function refreshPictures(){
        var scene=g.SceneManager&&g.SceneManager._scene;
        var container=scene&&scene._spriteset&&scene._spriteset._pictureContainer;
        if(!container||!Array.isArray(container.children))return;
        container.children.slice(0,256).forEach(function(sprite){
            try{
                refreshMzPicture(sprite);
                var info=sprite.dTextInfo;
                if(!info||typeof info.value!=="string"||typeof sprite.makeDynamicBitmap!=="function"||
                    typeof sprite.picture!=="function"||!sprite.picture()||sprite.picture().dTextInfo!==info)return;
                var last=dynamicPictures.get(sprite);
                if(last&&(last.info!==info||last.source!==info.value||last.bitmap!==sprite.bitmap))return;
                var previous=last?last.shown:info.value;
                if(pictureText(info.value)!==previous)sprite.makeDynamicBitmap();
            }catch(_){/* A disposed or custom picture must not abort other redraws. */}
        });
    }
    function install() {
        if(g.Sprite_Picture){
            wrap(g.Sprite_Picture.prototype,"makeDynamicBitmap",drawPicture);
            if(g.Window_Base&&typeof g.Window_Base.prototype.textSizeEx==="function"){
                wrap(g.Sprite_Picture.prototype,"updateBitmap",updatePictureText);
                wrap(g.Window_Base.prototype,"textSizeEx",measurePictureText);
            }
        }
        if(g.SceneManager)wrap(g.SceneManager,"renderScene",function(original){return function(){flushPaints();paintTitleCommands();return original.apply(this,arguments);};});
        // MZ renders via Graphics._onTick and has no SceneManager.renderScene.
        if(g.SceneManager&&typeof g.SceneManager.renderScene!=="function")
            wrap(g.SceneManager,"updateScene",function(original){return function(){
                var result=original.apply(this,arguments);
                paintTitleCommands();
                return result;
            };});
        // Constructors exist after plugin loading; boot-scene messages also need hooks.
        bitmapHooks();
        if(!g.Window_Base||!g.Window_Message)return false;
        wrap(g.Window_Message.prototype,"processDrawIcon",withMessageIcon);
        wrap(g.Window_Message.prototype,"createContents",function(original){return function(){
            creatingMessageContents++;try{return original.apply(this,arguments);}finally{creatingMessageContents--;}
        };});
        // Resolve the final name-window argument. Keep the original message and
        // the game's escape parser intact, including the optional outline color.
        function nameDisplay(original){
            function show(name){
                if(enabled&&typeof name==="string"){
                    var localized=translated(name);
                    if(localized!==undefined&&localized!==name){var args=Array.prototype.slice.call(arguments);args[0]=localized;return original.apply(this,args);}
                }
                return original.apply(this,arguments);
            }
            // The refresh queue only calls parameterless entry points. Keep
            // that contract for MZ without calling name-taking MV methods.
            return original.length===0?function(){return show.apply(this,arguments);}:show;
        }
        if(g.Window_NameBox){
            ["refresh","refreshDimmed","refreshTransparent"].forEach(function(method){
                if(typeof g.Window_NameBox.prototype[method]==="function")wrap(g.Window_NameBox.prototype,method,nameDisplay);
            });
        }
        if(typeof g.Window_Message.prototype._setNameTag==="function")
            wrap(g.Window_Message.prototype,"_setNameTag",nameDisplay);
        wrap(g.Window_Base.prototype,"convertEscapeCharacters",finalLocalized);
        if(Object.prototype.hasOwnProperty.call(g.Window_Message.prototype,"convertEscapeCharacters"))
            wrap(g.Window_Message.prototype,"convertEscapeCharacters",finalLocalized);
        wrap(g.Window_Base.prototype,"drawText",function(original){
            var regular=draw(original);
            return function(raw){
                if(!enabled||!localizationWrapper(raw))return regular.apply(this,arguments);
                var before=localizedPlainOwner;localizedPlainOwner=this;
                try{return regular.apply(this,arguments);}finally{localizedPlainOwner=before;}
            };
        });
        wrap(g.Window_Base.prototype,"drawTextEx",draw);
        [g.Window_Selectable,g.Window_Command,g.Window_Options].forEach(function(type){
            if(!type)return;
            ["drawAllItems","drawItem","redrawItem"].forEach(function(method){
                if(Object.prototype.hasOwnProperty.call(type.prototype,method))wrap(type.prototype,method,withMenuItem);
            });
        });
        if(g.Window_Command)wrap(g.Window_Command.prototype,"commandName",function(original){return function(){
            var name=original.apply(this,arguments);
            var drawing=renderingItem===this;
            var caption=commandLabel(name,this,drawing);
            if(drawing&&caption!==name)commandOutputs.set(this,caption);
            return caption;
        };});
        // File ids are data, even when an MV/MZ plugin paints the entire
        // slot as a single string. Only queue the authored system term.
        if(g.Window_SavefileList)wrap(g.Window_SavefileList.prototype,"drawFileId",function(original){return function(id){
            var owner=this,base=this.drawText,label=enabled&&g.TextManager&&g.TextManager.file;
            if(!valid(label)||!base||typeof id!=="number"||id<0||id%1!==0)return original.apply(this,arguments);
            var own=Object.prototype.hasOwnProperty.call(owner,"drawText");
            var slotDraw=function(value){
                if(this!==owner||typeof value!=="string"||value.slice(0,label.length)!==label)return base.apply(this,arguments);
                var suffix=value.slice(label.length);
                if(!/^[ \t]*[#:：]?[ \t]*\d+$/.test(suffix)||Number(suffix.replace(/\D/g,""))!==id)return base.apply(this,arguments);
                var args=Array.prototype.slice.call(arguments),before=this._fusionDrawing;
                args[0]=text(label,this,true,"rpg.text")+suffix;
                this._fusionDrawing=true;
                try{return base.apply(this,args);}finally{this._fusionDrawing=before;}
            };
            owner.drawText=slotDraw;
            try{return original.apply(owner,arguments);}
            finally{if(owner.drawText===slotDraw){if(own)owner.drawText=base;else delete owner.drawText;}}
        };});
        // Vanilla MV inherits this method; plugins may replace it on Message.
        // Cover both slots without hiding subsequent base-method replacements.
        wrap(g.Window_Base.prototype,"processNormalCharacter",function(original){return stateDrawing(wrapMessageCharacter(original));});
        wrap(g.Window_Base.prototype,"flushTextState",stateDrawing);
        if(typeof g.Window_Message.prototype.createTextBuffer==="function" && typeof g.Window_Message.prototype.flushTextState==="function")
            wrap(g.Window_Message.prototype,"processCharacter",wrapBufferedMessage);
        [g.Window_NameInput,g.Window_NameEdit].forEach(function(type){if(type)["refresh","drawChar","drawItem"].forEach(function(name){wrap(type.prototype,name,passthrough);});});
        if(hasEventMessages()){
            wrap(g.Game_Interpreter.prototype,"command101",beginEventMessage);
            wrap(g.Game_Message.prototype,"clear",function(original){return function(){
                if(this===g.$gameMessage)restorePausePaint(messagePage);
                if(this===g.$gameMessage){messageAhead=[];commandAheadPending=false;}
                if(openingMessage&&openingMessage.owner===this)openingMessage=null;
                var message=activeMessage();
                if(this===g.$gameMessage&&message)message._fusionLocalizedPage=null;
                return original.apply(this,arguments);
            };});
        }
        wrap(g.Window_Message.prototype,"updateMessage",function(original){
            var call=passthrough(original);
            return function(){
                var page=this._fusionPresentation;
                if(messagePage&&messagePage.owner===this&&messagePage.pausePaint&&!this.pause)restorePausePaint(messagePage);
                if(page&&this._textState&&page.skip&&page.cachedSkip)this._showFast=true;
                var value=call.apply(this,arguments);
                finishDialogue(this);
                return value;
            };
        });
        // Plugins also paint individual characters to temporary bitmaps while
        // measuring layout outside updateMessage(). The complete page is already queued.
        wrap(g.Window_Message.prototype,"processNormalCharacter",function(original){
            var native=passthrough(wrapMessageCharacter(original));
            return function(state){
                var instant=this._fusionPresentation&&this._fusionPresentation.cachedSkip;
                var result=native.apply(this,arguments);
                // Some plugins insert a delay after each glyph, even in native fast mode.
                // Authored pause and timing escape codes run outside processNormalCharacter.
                if(instant)this._waitCount=0;
                return result;
            };
        });
        if(g.Window_ChoiceList)["drawText","drawTextEx"].forEach(function(name){if(Object.prototype.hasOwnProperty.call(g.Window_ChoiceList.prototype,name))wrap(g.Window_ChoiceList.prototype,name,draw);});
        if(g.Game_Message&&g.Game_Message.prototype.allText&&g.Game_Message.prototype.allText._fusionHookOwner!==hookOwner)rawAllText=g.Game_Message.prototype.allText;
        wrap(g.Game_Message&&g.Game_Message.prototype,"allText",function(original){return function(){var raw=original.apply(this,arguments);return startingMessage&&startingMessage._fusionPresentation&&raw===startingMessage._fusionOriginal?startingMessage._fusionShownText:messageText(raw);};});
        wrap(g.Window_Message.prototype,"startMessage",function(original){return function(){
            var page=this._fusionPresentation=enabled?{message:g.$gameMessage,lines:g.$gameMessage&&g.$gameMessage._texts,evidenceStart:Date.now(),skip:skipping(this),swapped:false,finished:null}:null;
            if(g.$gameMessage&&rawAllText){
                var raw=this._fusionOriginal=rawAllText.call(g.$gameMessage);
                if(enabled){
                    var resolved=tableText(raw);
                    if(!tableToken(resolved))recordDisplay(resolved);
                    lastStandard=page;
                    if(page)evidence("seen",page,resolved,{ticket:selectedTicket,speaker:typeof g.$gameMessage.speakerName==="function"?String(g.$gameMessage.speakerName()||""):""});
                }
                var wanted=messageText(raw);
                this._fusionShownText=wanted;
            }
            this._fusionTextRedrawPending=false;this._fusionLocalizedPage=null;
            resetMessagePage(this);
            var previous=startingMessage;startingMessage=this;
            try {
                var result=original.apply(this,arguments);
                // Some MZ layout plugins replace or resize contents in updatePlacement,
                // after newPage, before the first character is actually drawn.
                var surface=this.contents,journal=messagePage;
                if(page&&surface&&journal&&journal.owner===this&&journal.presentation===page&&
                    (journal.bitmap!==surface||journal.ctx!==surface._context||journal.width!==surface.width||journal.height!==surface.height))
                    resetMessagePage(this);
                if(page&&page.skip){
                    var source=this._fusionLocalizedPage?this._fusionLocalizedPage.source:tableText(this._fusionOriginal);
                    page.cachedSkip=this._fusionShownText!==source;
                    if(page.cachedSkip){page.swapped=true;this._showFast=true;finishedPage(page,source,true);paintedPage(page,source);}
                    noteSwap(page.cachedSkip?"skipTranslated":"skipOriginal",0);
                }
                return result;
            } finally {startingMessage=previous;}
        };});
        wrap(g.Window_Message.prototype,"terminateMessage",function(original){return function(){
            if(messagePage&&messagePage.owner===this)restorePausePaint(messagePage);
            if(lastStandard)evidence("end",lastStandard,tableText(this._fusionOriginal));
            lastStandard=null;this._fusionPresentation=null;return original.apply(this,arguments);
        };});
        wrap(g.Window_Message.prototype,"newPage",function(original){return function(){var value=original.apply(this,arguments);resetMessagePage(this);return value;};});
        return true;
    }
    function refresh(all,changed,fontOnly,guard){
        if(titleOwner){titleDelay=0;if(!enabled)restoreTitles();}
        refreshBlocks(guard);
        var list=windows,choice=changedChoices(changed);windows=[];
        if(choice)list.push(choice);
        if(g.SceneManager&&g.SceneManager._scene&&g.SceneManager._scene._windowLayer)list=list.concat(g.SceneManager._scene._windowLayer.children||[]);
        list.filter(function(w,i){return list.indexOf(w)===i;}).forEach(function(w){try{
            if(!w.visible||w._destroyed||typeof w.refresh!=="function"||w.refresh.length!==0||w instanceof g.Window_Message)return;
            if(all||w===choice||Object.keys(w._fusionTexts||{}).some(function(key){return changed&&changed[key];})){
                w._fusionTexts=Object.create(null);w.refresh();
            }
        }catch(_){}});
        if(!fontOnly){refreshPictures();refreshMessageText();}
        redraw(guard);repaintMessageFont();
    }
    function refreshMessageText(){
        if(!enabled)restorePausePaint(messagePage);
        var message=activeMessage();
        if(message&&g.$gameMessage&&rawAllText&&g.$gameMessage.isBusy()){
            if(enabled&&message._fusionPresentation){finishDialogue(message);return;}
            if(!message._textState&&!message.pause&&!message._fusionPresentation&&
                !(typeof message.isAnySubWindowActive==="function"&&message.isAnySubWindowActive()))return;
            var wanted=displayedPageText(message,rawAllText.call(g.$gameMessage));
            if(message._fusionShownText!==wanted){
                repaintMessageText(message,wanted);
            }
        }
    }
    function disable(){choiceDisplay=null;choiceWindow=null;drawnChoices=null;paintPages.forEach(closeRowPage);paintPages.clear();paintCurrent="";paintQueries=[];flushPaints();enabled=false;refreshBlocks();activeBlocks=[];blockBytes=0;glyphRuns=new WeakMap();rowHistory=new WeakMap();singleLabels.clear();messageAhead=[];commandAheadPending=false;openingMessage=null;if(characters)characters.reset(false);characterFacts=Object.create(null);epoch++;queue=[];pending=Object.create(null);refresh(true);drawings.forEach(function(d){d.passive=true;});return {enabled:false,epoch:epoch};}
    var indexedLanguageOptions=null,localeForced=-1,localeVariable=0;
    function scriptLocale(value){
        if(typeof value!=="string")return "";
        var labels={"日本語":"ja","English":"en","中文":"zh","简体中文":"zh","繁體中文":"zh-Hant","한국어":"ko","Español":"es","Français":"fr","Deutsch":"de","Русский":"ru","Italiano":"it","Português":"pt"};
        if(labels[value])return labels[value];
        if(/^[a-z]{2,3}(?:[-_][a-z0-9]{2,8})*$/i.test(value))return value.replace(/_/g,"-");
        try{
            if(typeof Intl.DisplayNames==="function"){
                var locales=["en","ja","zh","ko","fr","es","de","it","pt","nl","ru","uk","pl","cs","sv","fi","el","tr","ar","hi","id","vi","th","da","hu","he"];
                for(var i=0;i<locales.length;i++){var locale=locales[i];if(new Intl.DisplayNames([locale],{type:"language"}).of(locale).toLowerCase()===value.toLowerCase())return locale;}
            }
        }catch(_){}
        return "";
    }
    function indexedLanguage(){
        var registry=g.$plugins;
        if(!Array.isArray(registry))return "";
        if(indexedLanguageOptions===null){
            indexedLanguageOptions=[];
            registry.some(function(plugin){
                if(!plugin||!plugin.status||!plugin.parameters)return false;
                var fields=plugin.parameters;
                return Object.keys(fields).some(function(k){
                    if(!/lang|lingu|locale/i.test(k)||typeof fields[k]!=="string"||!/^\s*\[/.test(fields[k]))return false;
                    try{var langs=JSON.parse(fields[k]).map(scriptLocale);if(langs.length<2||langs.some(function(v){return !v;}))return false;
                        indexedLanguageOptions=langs;
                        Object.keys(fields).forEach(function(field){
                            if(!/(?:force|fixed).*(?:lang|locale)|(?:lang|locale).*(?:force|fixed)/i.test(field))return;
                            var index=Number(fields[field]);if(!Number.isInteger(index))return;
                            if(/var/i.test(field))localeVariable=index;
                            else localeForced=index;
                        });
                        return true;}catch(_){return false;}
                });
            });
        }
        if(!indexedLanguageOptions.length)return "";
        if(localeForced>=0){
            var fixed=localeVariable>0&&g.$gameVariables?g.$gameVariables.value(localeVariable):localeForced;
            return indexedLanguageOptions[fixed]||"";
        }
        var config=g.ConfigManager||{},indices=[];
        Object.keys(config).filter(function(k){return /lang|lingu|locale/i.test(k);}).forEach(function(k){
            var v=config[k];if(typeof v==="number"&&indexedLanguageOptions[v])indices.push(v);
        });
        if(indices.length>0&&indices.every(function(i){return i===indices[0];}))return indexedLanguageOptions[indices[0]];
        return "";
    }
    function activeTextLanguage() {
        // i18next reports the resolved resource language separately from its requested locale.
        try {
            var i18n = g.i18next;
            if (!i18n || !i18n.isInitialized || typeof i18n.hasResourceBundle !== 'function') return indexedLanguage();
            var code = i18n.resolvedLanguage;
            if (typeof code !== 'string' || !/^[a-z]{2,3}(?:[-_][a-z0-9]{2,8})*$/i.test(code)) return '';
            var namespaces = [].concat(i18n.options && i18n.options.defaultNS || []);
            return namespaces.some(function(ns){ return i18n.hasResourceBundle(code,ns); }) ? code : '';
        } catch (_) { return ''; }
    }
    function command(q) {
        if(fields)fields.configure(q,epoch);
        if(q.op==="fontPreferences") {
            if(!customFont||!customFont.configure)throw new Error("Font switching unavailable");
            return customFont.configure(q).then(function(receipt){var active=enabled||fontIndependent();return Object.assign(receipt,{enabled:enabled,writebackPending:active,restorePending:active&&q.mode==='default',messageRedrawPending:active&&messageFontResult.messageRedrawPending,messageRedrawn:active&&messageFontResult.messageRedrawn});});
        }
        if(q.op==="translationResetShells"&&q.epoch===epoch){
            keepOriginal=Object.create(null);localizedIds=Object.create(null);localizedManual=Object.create(null);localizedShells=Object.create(null);
            return {epoch:epoch};
        }
        if(q.op==="translationForgetExact"&&q.epoch===epoch){
            if(q.all===true){exactStartup=Object.create(null);rawExact=Object.create(null);exactVariants=Object.create(null);lookupIndex=null;return {epoch:epoch};}
            var removed=Array.isArray(q.sources)?q.sources:[];
            removed.forEach(forgetExact);
            lookupIndex=null;return {epoch:epoch,accepted:removed.length};
        }
        if(q.op==="translationPrepare"||q.op==="translationDisable")replaceMenuLabels({});
        if((q.op==="translationEnable"||q.op==="translationPoll")&&q.menuLabels&&(q.epoch==null||q.epoch===epoch)){
            replaceMenuLabels(q);
            if(q.op==="translationPoll"&&enabled)refresh(true);
        }
        if(q.op==="translationPrepare"){choiceDisplay=null;choiceWindow=null;drawnChoices=null;pageEvents=[];aheadTickets=new WeakMap();selectedTicket=0;lastStandard=null;rowTerminal=Object.create(null);watchedRows.clear();resetPaintCatalog();paintPages.clear();paintOwners=new WeakMap();paintTotals=newPaintTotals();growthEvidence=[];pendingSlots=Object.create(null);}
        if(q.op==="translationPrepare"&&q.preserveStartup&&typeof q.snapshotId==="string"&&q.snapshotId){
            var retained=startupId===q.snapshotId;
            if(!retained){exactStartup=Object.create(null);rawExact=Object.create(null);exactVariants=Object.create(null);}
            startupId=q.snapshotId;reconciling=true;allowLive=false;epoch++;
            cache=Object.create(null);outputs=Object.create(null);lookupIndex=null;
            templates=Object.create(null);templateBuckets=Object.create(null);
            if(!retained){keepOriginal=Object.create(null);localizedIds=Object.create(null);localizedManual=Object.create(null);localizedShells=Object.create(null);}
            splitMessages=Object.create(null);pending=Object.create(null);retry=Object.create(null);queue=[];
            return {epoch:epoch,fieldFormats:!!fields,exactStartupPrime:true,retained:retained,deltaPrime:true,localizedShells:true,lineExclusions:true,
                liveScriptLookahead:hasEventMessages(),characterRuntimeContract:characters?characters.prepare(q):null};
        }
        if(q.op==="translationPrepare") {openingHealthy=false;healthUntil=0;seenSamples=Object.create(null);sourcePaths=Object.create(null);if(enabled)disable();startupId="";reconciling=false;allowLive=true;exactStartup=Object.create(null);lookupIndex=null;splitMessages=Object.create(null);keepOriginal=Object.create(null);enabled=false;singleLabels.clear();messageAhead=[];commandAheadPending=false;openingMessage=null;characterFacts=Object.create(null);epoch++;cache=Object.create(null);templates=Object.create(null);templateBuckets=Object.create(null);localizedIds=Object.create(null);localizedShells=Object.create(null);localizedManual=Object.create(null);outputs=Object.create(null);pending=Object.create(null);retry=Object.create(null);queue=[];return {enabled:false,epoch:epoch,fieldFormats:!!fields,exactStartupPrime:true,localizedShells:true,lineExclusions:true,liveScriptLookahead:hasEventMessages(),characterRuntimeContract:characters?characters.prepare(q):null};}
        if(q.op==="translationLocalizedShells"){
            if(q.epoch!==epoch||enabled&&!reconciling&&!startupId)return {accepted:0,epoch:epoch};
            var accepted=0;
            (Array.isArray(q.entries)?q.entries:[]).slice(0,128).forEach(function(entry){
                if(entry&&entry.keepOriginal===true&&valid(entry.source)){keepOriginal[key(entry.source)]=true;accepted++;return;}
                if(!entry||!valid(entry.source)||!compatible(entry.source,entry.text))return;
                if(entry.manual&&!localizationWrapper(entry.source)){localizedManual[entry.source]=entry.text;accepted++;return;}
                if(!localizationWrapper(entry.source))return;
                localizedShells[entry.source]=entry.text;rememberLocalized(entry.source,entry.text);accepted++;
            });
            return {accepted:accepted,epoch:epoch};
        }
        if(q.op==="translationEnable") {paintCatalogueExpected=q.paintCatalogExpected===true;if(q.prepared&&q.epoch!=null&&q.epoch!==epoch)return {enabled:enabled,epoch:epoch,stale:true};if(!q.prepared){exactStartup=Object.create(null);lookupIndex=null;splitMessages=Object.create(null);keepOriginal=Object.create(null);epoch++;cache=Object.create(null);templates=Object.create(null);templateBuckets=Object.create(null);localizedIds=Object.create(null);localizedShells=Object.create(null);localizedManual=Object.create(null);outputs=Object.create(null);pending=Object.create(null);retry=Object.create(null);queue=[];}enabled=true;reconciling=false;allowLive=q.liveFill!==false;openingPolicy(q);if(install())refresh(true,null,false,!!startupId);return {enabled:true,epoch:epoch};}
        if(q.op==="translationDisable"){var restored=disable();restored.revealReport=takeRevealReport();return restored;}
        if(q.op==="translationPoll"){acceptPaintCatalog(q.paintCatalog);
            if(Array.isArray(q.paintFallbackAnswers))q.paintFallbackAnswers.forEach(function(e){
                if(e&&typeof e.source==="string"&&typeof e.text==="string"&&e.text){if(paintFallbacks.size>=256)paintFallbacks.delete(paintFallbacks.keys().next().value);paintFallbacks.set(e.source,e.text);}
            });rowTerminal=Object.create(null);
            (Array.isArray(q.terminalRows)?q.terminalRows:[]).forEach(function(e){if(e&&typeof e.source==="string")rowTerminal[e.source]=e.reason;});
            watchedRows.clear();openingPolicy(q);if(enabled){flushPaints();observePaintPages(Array.isArray(q.paintMatches)?q.paintMatches:[]);observeStableBlocks(q.liveFill!==false);submitSingleLabels();if(checkDrawings||Date.now()>=nextPassiveScan&&drawings.some(function(d){return d.passive;})){checkDrawings=false;nextPassiveScan=Date.now()+300;redraw(!!startupId);}var revision=hookRevision;if(install()&&hookRevision!==revision)refresh(true);if(g.$gameMessage&&rawAllText&&g.$gameMessage.isBusy())messageText(rawAllText.call(g.$gameMessage));else if(characters)characters.release('message');}var role=characters?characters.poll(q,compatible):{};var msg=g.$gameMessage,options=msg&&msg._choices,group=null;
            var current="";
            // A plugin can return from command101 before the message window
            // reports busy. Deliver that prediction once before scanning idle waits.
            if(!enabled||!allowLive||q.liveFill===false)messageAhead=[];
            else if(!commandAheadPending&&msg&&rawAllText&&!msg.isBusy()&&hasEventMessages())
                messageAhead=upcomingWhileIdle();
            commandAheadPending=false;
            if(enabled&&msg&&rawAllText&&msg.isBusy()){
                var raw=rawAllText.call(msg),message=activeMessage(),localized=message&&message._fusionLocalizedPage;
                // The localization plugin chooses the displayed language during conversion.
                // Its undecoded wrapper is never an authored foreground translation source.
                if(localizationWrapper(raw)){
                    if(localized&&localized.raw===raw)current=displayBoundary(localized.source);
                }else{
                    var resolvedRaw=tableText(raw);
                    if(!tableToken(resolvedRaw))current=expand(key(resolvedRaw));
                }
            }
            var question=current;
            var currentSlot="";if(!current&&enabled){current=paintCurrent;currentSlot=paintCurrentSlot;}
            if(current){var index=queue.indexOf(current);if(index>0){queue.splice(index,1);queue.unshift(current);}}
            var labels=enabled&&choiceSet(options);
            if(labels){
                if(!question&&Array.isArray(msg._texts))question=tableText(msg._texts.slice(-4).join("\n"));
                if(tableToken(question)||localizationWrapper(question))question="";
                question=question.slice(-1200);
                labels.forEach(function(label){observeChoice(label,null);});
                group={question:question,options:labels,linearPrevious:question&&question.length<=600?[question]:[]};
            }
            updateChoiceDisplay(group,q.choiceDisplay);
            var outgoing=enabled?queue.splice(0,8):[],origins=Object.create(null),slots=Object.create(null);outgoing.forEach(function(s){if(pendingSlots[s])slots[s]=pendingSlots[s];delete pendingSlots[s];origins[s]=sourcePaths[s]||"rpg.text";delete sourcePaths[s];});
            return Object.assign({menuHits:menuHits.splice(0),watchedRows:collectionKeys(watchedRows),paintCatalogVersion:1,paintResync:paintResync,paintConfirmed:paintConfirmed,paintFallback:paintFallbackRequests,currentPaintSlot:currentSlot,sourceSlots:slots,paintPrefixes:paintQueries,growthEvidence:growthEvidence.splice(0),revealReport:takeRevealReport(),sourcePaths:origins,enabled:enabled,epoch:epoch,currentMessage:current,choiceGroup:group,observedDisplay:enabled?takeDisplayObservations():[],activeTextLanguage:activeTextLanguage(),texts:outgoing,displayCandidates:enabled?catalogCandidates():[],ahead:enabled?messageAhead:[]},role);}
        if(q.op==="translationRetry") {if(enabled&&q.epoch===epoch&&typeof q.source==="string"){delete pending[q.source];retry[q.source]=Date.now()+30000;}return {accepted:0};}
        if(q.op==="translationApply") {
            if((!enabled&&!q.prime)||q.epoch!==epoch)return {accepted:0,epoch:epoch,stale:true};var count=0,changed=Object.create(null),acceptedPairs=[];
            if(q.prime&&q.exactOnly){
                if(q.replaceExact)exactStartup=Object.create(null);
                (Array.isArray(q.entries)?q.entries:[]).slice(0,256).forEach(function(e){
                    if(!e||typeof e.source!=="string"||typeof e.text!=="string"||!e.text.trim())return;
                    rememberExact(e.source,e.text);changed[e.source]=changed[key(e.source)]=true;acceptedPairs.push({source:e.source,text:e.text});
                });
                lookupIndex=null;
                if(enabled&&!reconciling)refresh(false,changed,false,!!startupId);
                var primeReceipt={accepted:acceptedPairs.length,epoch:epoch},hash=storedPairsHash(acceptedPairs);
                if(hash!==null)primeReceipt.sourcePairsHash=hash;return primeReceipt;
            }
            (Array.isArray(q.entries)?q.entries:[]).slice(0,256).forEach(function(entry){
                if(!entry||!valid(entry.source)||typeof entry.text!=="string")return;
                var normalized=key(entry.source);
                if(!q.prime&&!q.qualityChecked&&normalized.indexOf("\n")>=0&&paragraphs(normalized).filter(function(s){return s.trim();}).length>key(entry.text).split("\n").filter(function(s){return s.trim();}).length){
                    delete pending[normalized];
                    if(Object.keys(splitMessages).length<256)splitMessages[normalized]=true;
                    paragraphs(normalized).forEach(function(line){if(lineNeedsLookup(line)&&translated(line)===undefined)text(line,null,true);});
                    return;
                }
                if((q.qualityChecked===true && entry.text.trim() && entry.text.length<=12000 && entry.text.indexOf("\x00")<0)||compatible(entry.source,entry.text)){delete splitMessages[normalized];cache[entry.source]=entry.text;cache[normalized]=key(entry.text);rememberLocalized(entry.source,entry.text);if(/\\[VNP]\[\d+\]|\\G\b/i.test(normalized))registerTemplate(normalized,key(entry.text));changed[entry.source]=changed[normalized]=true;outputs[entry.text]=true;delete pending[entry.source];delete pending[normalized];delete retry[entry.source];acceptedPairs.push({source:entry.source,text:entry.text});count++;}});
            if(count)lookupIndex=null;
            acceptedPairs=acceptedPairs.map(function(pair){return {source:pair.source,text:cache[pair.source]};});
            queue=queue.filter(function(s){return !Object.prototype.hasOwnProperty.call(cache,s);});if(count&&enabled)refresh(false,changed,false,startupId?"live":false);var receipt={accepted:count,epoch:epoch},proof=storedPairsHash(acceptedPairs);if(proof!==null)receipt.sourcePairsHash=proof;return receipt;
        }
        throw new Error("未知翻译操作。");
    }
    function startup(document){
        if(!document||typeof document.snapshotId!=="string"||!Array.isArray(document.entries)||!Array.isArray(document.shells))return false;
        startupId=document.snapshotId;
        for(var i=0;i<document.shells.length;i+=128)
            command({op:"translationLocalizedShells",epoch:epoch,entries:document.shells.slice(i,i+128)});
        document.entries.forEach(function(e){
            if(e&&typeof e.source==="string"&&typeof e.text==="string"){
                rememberExact(e.source,e.text);
            }
        });
        lookupIndex=null;enabled=true;allowLive=false;install();return true;
    }
    install();
    return {acceptFields:function(q){
        if(fields)fields.configure(q,epoch);
        if(q.menuLabels&&(q.epoch==null||q.epoch===epoch)){replaceMenuLabels(q);if(enabled)refresh(true);}
    },command:command,startup:startup,disable:disable,ensureInstalled:install,lookup:function(value){return translated(value)||"";},capture:text};
}
if(typeof window==="undefined"&&typeof module!=="undefined")module.exports=createFusionRpgTranslation;
