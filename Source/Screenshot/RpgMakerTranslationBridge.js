/* Fusion RPG MV/MZ text cache and display hooks. Game data and saves stay original. */
function createFusionRpgTranslation(g) {
    "use strict";
    var enabled=false,cache=Object.create(null),outputs=Object.create(null),pending=Object.create(null),retry=Object.create(null),queue=[],windows=[],hooks=[],epoch=0,hookRevision=0,hookOwner={};
    var drawings=[],drawingBytes=0,replaying=false,rawAllText=null,displayDepth=0,localizedPlainOwner=null;
    var creatingMessageContents=0;
    var messagePage=null,messageCanvas=null,messageDrawScope=null,messageReplaying=false;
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
        var fragments=body.split(/(\\C\[\d{1,3}\])/ig),color=0,runs=[];
        for(var i=0;i<fragments.length;i++){
            if(i%2){color=Number(fragments[i].slice(3,-1));continue;}
            if(/[\\<>\x00-\x09\x0b-\x1f]/.test(fragments[i]))return null;
            if(fragments[i])runs.push({text:fragments[i],color:color});
        }
        return {runs:runs,wrapped:wrapped,colored:fragments.length>1};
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
            this._fusionLocalizedPage={raw:raw,source:selected};
            this._fusionShownText=found===undefined?selected:found;
            if(messagePage&&messagePage.owner===this)messagePage.painted=this._fusionShownText;
        }
        if(found===undefined){text(displayBoundary(selected),this,true);return displayed;}
        // The engine already parsed the source. Deliver equivalent escape
        // tokens to its painter without invoking the third-party converter again.
        return displayed.indexOf("\x1b")>=0?found.replace(/\\/g,"\x1b"):found;
    };}
    function messageText(source){
        if(localizationWrapper(source))return source;
        if(!enabled||!characters)return text(source,null,true);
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
            try{return g.$gameVariables?String(g.$gameVariables.value(Number(id))):code;}catch(_){return code;}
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
    function translated(value){
        if(Object.prototype.hasOwnProperty.call(cache,value))return cache[value];
        var normalized=key(value),result=cache[normalized];
        if(result===undefined)result=templateTranslation(normalized);
        if(result===undefined&&normalized.indexOf("\n")>=0){
            var lines=normalized.split("\n"),all=true;
            result=lines.map(function(line){if(!valid(line))return line;var found=cache[line];if(found===undefined)found=templateTranslation(line);if(found!==undefined)return found;all=false;return line;}).join("\n");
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
    function text(value,owner,priority) {
        if(!enabled||!valid(value)||localizationWrapper(value)||/^(?:Loading\s+)?(?:img|audio|movies|data|js)[\/\\].+\.(?:png|jpg|jpeg|webp|ogg|m4a|wav|webm|mp4|json|js)(?:\?\S*)?$/i.test(value.trim()))return value;
        if(characters&&characters.isOutput(value))return value;
        var found=translated(value);if(found!==undefined)return found;
        if(outputs[value])return value;
        var originalValue=value;value=key(value);
        // A message may contain only a variable marker. Capture its current
        // display value, not the marker or the script that assigned it. Reads
        // use the same bounded V/N/P/G expansion as cached templates; neither
        // the message data nor the underlying game variables are overwritten.
        var expanded=expand(value);
        if(expanded!==value){
            value=expanded;
            found=translated(value);if(found!==undefined)return /<WordWrap>/i.test(originalValue)&&!/<WordWrap>/i.test(found)?"<WordWrap>"+found:found;
            if(!valid(value)||outputs[value])return originalValue;
        }
        if(owner){owner._fusionTexts=owner._fusionTexts||Object.create(null);owner._fusionTexts[value]=true;}
        if(Object.prototype.hasOwnProperty.call(cache,value))return cache[value];
        if(owner&&windows.indexOf(owner)<0&&windows.length<100)windows.push(owner);
        if(!pending[value]&&(!retry[value]||retry[value]<Date.now())&&Object.keys(pending).length<256){pending[value]=true;if(priority)queue.unshift(value);else queue.push(value);}
        return originalValue;
    }
    // Only look through straight-line Show Text commands in the active interpreter.
    // Branches, transfers, calls and plugin commands can select different dialogue.
    var messageAhead=[], openingMessage=null;
    function hasEventMessages(){
        return !!(g.Game_Interpreter&&typeof g.Game_Interpreter.prototype.command101==="function"&&
            g.Game_Message&&typeof g.Game_Message.prototype.allText==="function"&&
            g.Window_Message&&typeof g.Window_Message.prototype.updateLoading==="function");
    }
    function eventMessages(interpreter){
        var list=interpreter._list,pos=interpreter._index,first=list&&list[pos],pages=[];
        if(!first||first.code!==101)return pages;
        var end=Math.min(list.length,pos+64);
        while(pos<end&&pages.length<4){
            var item=list[pos++];
            if(!item||item.indent!==first.indent)break;
            if(item.code!==101){
                // Comments, waits, sound and picture changes leave the event on this path.
                if([108,408,230,231,232,233,234,235,241,242,245,246,249,250,251].indexOf(item.code)>=0)continue;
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
            if(valid(source)&&!localizationWrapper(source)&&pages.indexOf(source)<0)pages.push(source);
        }
        return pages;
    }
    function beginEventMessage(original){
        return function(){
            if(enabled&&g.$gameMessage&&!g.$gameMessage.isBusy())messageAhead=eventMessages(this);
            return original.apply(this,arguments);
        };
    }
    function pendingMessageStart(original){
        return function(){
            if(original.apply(this,arguments))return true;
            var gameMessage=g.$gameMessage;
            if(!enabled||this._textState||this.pause||!gameMessage||!rawAllText||!gameMessage.hasText||
                !gameMessage.hasText()||(gameMessage.scrollMode&&gameMessage.scrollMode())||(this.isAnySubWindowActive&&this.isAnySubWindowActive()))return false;
            var source=rawAllText.call(gameMessage);
            if(typeof source!=="string"||localizationWrapper(source))return false;
            var normalized=key(source);
            if(!valid(normalized)||outputs[source]||translated(source)!==undefined)return false;
            var requestKey=expand(normalized),now=Date.now();
            if(!openingMessage||openingMessage.owner!==gameMessage||openingMessage.source!==source){
                openingMessage={owner:gameMessage,source:source,requestKey:null,deadline:now+3000};
            }
            // text() queues the displayed actor name or variable value. A change before
            // the first glyph must follow the same request without extending the wait.
            if(openingMessage.requestKey!==requestKey){
                openingMessage.requestKey=requestKey;
                messageText(source);
            }
            return !!pending[requestKey]&&now<openingMessage.deadline;
        };
    }
    function wrap(proto,name,make) {
        if(!proto||typeof proto[name]!=="function"||proto[name]._fusionHookOwner===hookOwner)return;
        var original=proto[name],replacement=make(original);replacement._fusionHookOwner=hookOwner;
        proto[name]=replacement;hookRevision++;
        // A late plugin can replace an entry. Keep one ownership record per slot.
        hooks=hooks.filter(function(h){return h.proto!==proto||h.name!==name;});
        hooks.push({proto:proto,name:name,original:original,replacement:replacement});
    }
    function protectedWindow(w){return !!((g.Window_NameInput&&w instanceof g.Window_NameInput)||(g.Window_NameEdit&&w instanceof g.Window_NameEdit));}
    // Whole dialogue is translated before the engine reveals it. Never translate
    // its individual glyphs again, nor character keyboards or editable names.
    function passthrough(original){return function(){displayDepth++;try{return original.apply(this,arguments);}finally{displayDepth--;}};}
    var plainWindowDraw=null;
    function draw(original){return function(value){
        if(protectedWindow(this)||(g.Window_Message&&this instanceof g.Window_Message)||this._fusionDrawing)return passthrough(original).apply(this,arguments);
        var a=Array.prototype.slice.call(arguments);a[0]=text(value,this,true);this._fusionDrawing=true;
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
        if(name==="clear"||name==="destroy"||name==="resize")return null;
        var b=name==="blt",x=Number(args[b?5:0]),y=Number(args[b?6:1]);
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
        var w=Math.min(bitmap.width,Math.ceil(x+width+pad))-left,h=Math.min(bitmap.height,Math.ceil(y+height+Math.max(pad,8)))-top;
        return w>0&&w<=2048&&h>0&&h<=256?{x:left,y:top,w:w,h:h}:null;
    }
    function captureLine(bitmap,original,args,source){
        var area=drawArea(bitmap,args),ctx=bitmap._context;
        if(!area||!ctx||typeof ctx.getImageData!=="function"){forget(bitmap,area);return null;}
        for(var i=drawings.length-1;i>=0;i--){
            var old=drawings[i];
            if(old.bitmap!==bitmap||!intersects(old,area))continue;
            if(old.source===source&&old.parts===undefined&&old.original===original&&old.x===area.x&&old.y===area.y&&old.w===area.w&&old.h===area.h&&
                old.args.length===args.length&&old.args.slice(1).every(function(v,j){return v===args[j+1];})&&styleKeys.every(function(k){return old.styles[k]===bitmap[k];}))return old;
            break;
        }
        forget(bitmap,area);
        var bytes=area.w*area.h*4;
        while(drawings.length&&(drawingBytes+bytes>16*1024*1024||drawings.length>=256))drawingBytes-=drawings.shift().bytes;
        try{
            var d={bitmap:bitmap,original:original,args:args.slice(),source:source,shown:source,passive:!enabled,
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
                    }else if(name==='clip'||current.ops.length)blockMessagePage(current);
                    else current.image=null;
                }
                var value;
                try{value=original.apply(this,arguments);}catch(error){blockMessagePage(current);throw error;}
                if(op&&!current.blocked){
                    current.characters+=op.args[0].length;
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
        var bitmap=message.contents;
        messagePage={owner:message,bitmap:bitmap,ctx:bitmap._context,width:bitmap.width,height:bitmap.height,image:null,ops:[],calls:[],characters:0,blocked:false,fontKey:fontKey(),painted:message._fusionShownText};
        watchMessageCanvas(messagePage);
    }
    function captureMessageDraw(bitmap,original,args){
        var page=messagePage,previous=messageDrawScope;
        // A plugin may alias an already wrapped Bitmap.drawText. Keep one logical draw
        // while the outer call records all native fill and outline operations.
        if(page&&previous&&previous.page===page)return original.apply(bitmap,args);
        if(!page||page.owner!==activeMessage()||page.bitmap!==bitmap||page.owner.contents!==bitmap||page.ctx!==bitmap._context)return original.apply(bitmap,args);
        // The current original page also needs a bounded paint journal so a
        // font chosen before translation can redraw without restarting reveal.
        // This records Canvas operations only, never translation input/cache.
        if(page.blocked)return original.apply(bitmap,args);
        if(page.width!==bitmap.width||page.height!==bitmap.height||!messageCanvas||messageCanvas.hooks.some(function(h){return page.ctx[h.name]!==h.wrapper;})){blockMessagePage(page);return original.apply(bitmap,args);}
        try{
            if(!page.image){
                if(!(page.width>0&&page.height>0)||page.width*page.height*4>8*1024*1024)throw Error('Message image limit');
                page.image=page.ctx.getImageData(0,0,page.width,page.height);
            }
            messageDrawScope={page:page,nativeFamily:String(bitmap.fontFace||'sans-serif')};
            if(!messageReplaying&&args[0]!==""&&page.calls.length<2048){
                var style={};['fontFace','fontSize','fontBold','fontItalic','textColor','outlineColor','outlineWidth','paintOpacity'].forEach(function(k){style[k]=bitmap[k];});
                var transform=args[2]>=bitmap.height&&g.Imported&&g.Imported.YEP_MessageCore?messageTransform(page.ctx):null;
                var wrapMeasurement=!!(transform&&transform.a===1&&transform.d===1&&!transform.b&&!transform.c&&!transform.e&&!transform.f);
                page.calls.push({args:Array.prototype.slice.call(args),style:style,original:original,wrapMeasurement:wrapMeasurement});
            }
        }catch(_){blockMessagePage(page);}
        try{return original.apply(bitmap,args);}finally{messageDrawScope=previous;}
    }
    function repaintMessageText(message,wanted){
        var page=messagePage;
        // Never call startMessage/updateMessage here: that would replay waits,
        // name-box effects, choices and plugin callbacks. Only finished plain
        // pages whose complete paint journal matches the source are eligible.
        message._fusionTextRedrawPending=true;
        if(message._textState||!page||page.owner!==message||page.bitmap!==message.contents||page.blocked||!page.image||!page.calls.length)return false;
        if(page.width!==page.bitmap.width||page.height!==page.bitmap.height||!messageTransform(page.ctx)||!messageCanvas||messageCanvas.hooks.some(function(h){return page.ctx[h.name]!==h.wrapper;}))return false;
        if(page.original&&page.original.text===wanted){
            messageReplaying=true;
            try{page.ctx.putImageData(page.original.image,0,0);page.calls=page.original.calls;page.ops=page.original.ops;page.painted=wanted;page.fontKey=page.original.fontKey;message._fusionShownText=wanted;message._fusionTextRedrawPending=false;if(page.bitmap._setDirty)page.bitmap._setDirty();else if(page.bitmap._baseTexture&&page.bitmap._baseTexture.update)page.bitmap._baseTexture.update();return true;}
            catch(_){return false;}finally{messageReplaying=false;}
        }
        var before=messageRuns(page.painted),after=messageRuns(wanted),calls=page.calls,first=calls[0];
        if(!before||!after||!after.runs.length)return false;
        if(before.wrapped){
            // YEP measures widths by painting a second copy below the contents.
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
        var height=first.args[4],width=bitmap.width-x-4,maxLines=Math.floor((bitmap.height-y)/height),saved={},image,oldOps=page.ops,oldCalls=page.calls;
        if(!(height>0&&width>0&&maxLines>0)||typeof bitmap.measureTextWidth!=='function')return false;
        keys.forEach(function(k){saved[k]=bitmap[k];bitmap[k]=first.style[k];});
        try{
            var spans=[],row=0,offset=0,span=null;
            for(var i=0;i<after.runs.length;i++){
                var run=after.runs[i],ink=after.colored?paintColor(message,run.color):first.style.textColor;
                if(!ink)return false;
                var glyphs=run.text.match(/[\uD800-\uDBFF][\uDC00-\uDFFF]|[\s\S]/g)||[];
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
            image=page.ctx.getImageData(0,0,page.width,page.height);
            if(!page.original)page.original={text:page.painted,image:image,calls:page.calls,ops:oldOps,fontKey:page.fontKey};
            messageReplaying=true;page.ctx.putImageData(page.image,0,0);messageReplaying=false;
            page.calls=[];page.ops=[];page.characters=0;
            spans.forEach(function(part){
                if(!part.text)return;
                bitmap.textColor=part.color;
                captureMessageDraw(bitmap,first.original,[part.text,x+part.x,y+part.row*height,width-part.x,height,'left']);
            });
            page.painted=wanted;page.fontKey=fontKey();
            message._fusionShownText=wanted;message._fusionTextRedrawPending=false;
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
        if(!page.image||!page.ops.length||!messageCanvas||messageCanvas.hooks.some(function(h){return page.ctx[h.name]!==h.wrapper;})){messageFontResult.messageRedrawPending=true;return;}
        var ctx=page.ctx,before;
        try{before=ctx.getImageData(0,0,page.width,page.height);}catch(_){messageFontResult.messageRedrawPending=true;return;}
        messageReplaying=true;
        try{
            ctx.putImageData(page.image,0,0);
            page.ops.forEach(function(op){
                ctx.save();try{
                    Object.keys(op.styles).forEach(function(name){ctx[name]=op.styles[name];});
                    ctx.font=key?messageFont(op.styles.font,JSON.stringify(key)):op.nativeFont;
                    ctx.setTransform.apply(ctx,op.matrix);op.original.apply(ctx,op.args);
                }finally{ctx.restore();}
            });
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
        ["clear","clearRect","blt","fillRect","gradientFillRect","destroy","resize"].forEach(function(name){
            wrap(g.Bitmap.prototype,name,function(original){return function(){
                if(!replaying)forget(this,paintArea(name,arguments));
                if(!messageReplaying&&messagePage&&messagePage.bitmap===this){
                    if(name==="clear")resetMessagePage(messagePage.owner);
                    else if(name==="destroy")blockMessagePage(messagePage);
                }
                return original.apply(this,arguments);
            };});
        });
        wrap(g.Bitmap.prototype,"drawText",function(original){return function(value){
            if(localizedPlainOwner&&enabled&&!replaying&&!localizationWrapper(value)){
                var finalArgs=Array.prototype.slice.call(arguments);finalArgs[0]=text(value,localizedPlainOwner,true);
                return captureMessageDraw(this,original,finalArgs);
            }
            if(replaying||messagePage&&messagePage.bitmap===this)return captureMessageDraw(this,original,arguments);
            var args=Array.prototype.slice.call(arguments);
            if(drawingState&&drawingState.owner.contents===this){
                captureStatePart(this,original,args);return captureMessageDraw(this,original,args);
            }
            if(displayDepth){
                if(plainWindowDraw&&plainWindowDraw.owner.contents===this&&value===plainWindowDraw.shown&&valid(plainWindowDraw.raw)){
                    var line=captureLine(this,original,args,plainWindowDraw.raw);
                    if(line)line.shown=value;
                }
                return captureMessageDraw(this,original,args);
            }
            // Isolated glyph calls carry no reliable source sentence or order.
            if(!valid(value)||Array.from(String(value).trim()).length<2||outputs[value]){
                singleDraw(this,original,args);
                return captureMessageDraw(this,original,args);
            }
            var wanted=text(value,null,true),record=captureLine(this,original,args,value);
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
            if(wrapSegmenter){
                Array.from(wrapSegmenter.segment(value)).forEach(function(p){pieces.push({at:p.index,text:p.segment});});
            }else{
                // Old NW.js has no dictionary break iterator. Use unambiguous boundaries only.
                var tokens=/[A-Za-z0-9]+(?:[.'’,-][A-Za-z0-9]+)*|[^\x00-\x7f，。！？、；：（）「」『』【】《》“”‘’…]+|[\s\S]/g,m;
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
    function redraw(){
        replaying=true;
        try{var visible=null;drawings.forEach(function(d){
            if(d.pendingGlyph||d.parts!==undefined&&d.parts!==d.source)return;
            if(d.passive){
                if(!enabled)return;
                if(!visible)visible=visibleBitmaps();
                if(!visible.has(d.bitmap))return;
                text(d.source,null,true);d.passive=false;
            }
            var replacement=enabled?translated(d.source):undefined;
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
    function install() {
        // Constructors exist after plugin loading; boot-scene messages also need hooks.
        bitmapHooks();
        if(!g.Window_Base||!g.Window_Message)return false;
        wrap(g.Window_Message.prototype,"createContents",function(original){return function(){
            creatingMessageContents++;try{return original.apply(this,arguments);}finally{creatingMessageContents--;}
        };});
        // Resolve the final name-window argument. Keep the original message and
        // the game's escape parser intact, including the optional outline color.
        function nameDisplay(original){return function(name){
            if(enabled&&typeof name==="string"){
                var localized=translated(name);
                if(localized!==undefined&&localized!==name){var args=Array.prototype.slice.call(arguments);args[0]=localized;return original.apply(this,args);}
            }
            return original.apply(this,arguments);
        };}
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
        if(g.Window_Command)wrap(g.Window_Command.prototype,"commandName",function(original){return function(){
            var name=original.apply(this,arguments);
            return typeof name==="string"?text(name,this,false):name;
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
            wrap(g.Window_Message.prototype,"updateLoading",pendingMessageStart);
            wrap(g.Game_Message.prototype,"clear",function(original){return function(){
                if(openingMessage&&openingMessage.owner===this)openingMessage=null;
                return original.apply(this,arguments);
            };});
        }
        wrap(g.Window_Message.prototype,"updateMessage",function(original){var call=passthrough(original);return function(){var value=call.apply(this,arguments);if(!this._textState&&this._fusionTextRedrawPending&&g.$gameMessage&&rawAllText&&g.$gameMessage.isBusy())repaintMessageText(this,messageText(rawAllText.call(g.$gameMessage)));return value;};});
        // Plugins also paint individual characters to temporary bitmaps while
        // measuring layout outside updateMessage(). The complete page is already queued.
        wrap(g.Window_Message.prototype,"processNormalCharacter",function(original){return passthrough(wrapMessageCharacter(original));});
        if(g.Window_ChoiceList)["drawText","drawTextEx"].forEach(function(name){if(Object.prototype.hasOwnProperty.call(g.Window_ChoiceList.prototype,name))wrap(g.Window_ChoiceList.prototype,name,draw);});
        if(g.Game_Message&&g.Game_Message.prototype.allText&&g.Game_Message.prototype.allText._fusionHookOwner!==hookOwner)rawAllText=g.Game_Message.prototype.allText;
        wrap(g.Game_Message&&g.Game_Message.prototype,"allText",function(original){return function(){return messageText(original.apply(this,arguments));};});
        wrap(g.Window_Message.prototype,"startMessage",function(original){return function(){
            if(g.$gameMessage&&rawAllText){this._fusionOriginal=rawAllText.call(g.$gameMessage);this._fusionShownText=messageText(this._fusionOriginal);}
            this._fusionTextRedrawPending=false;this._fusionLocalizedPage=null;
            resetMessagePage(this);
            return original.apply(this,arguments);
        };});
        wrap(g.Window_Message.prototype,"newPage",function(original){return function(){var value=original.apply(this,arguments);resetMessagePage(this);return value;};});
        return true;
    }
    function refresh(all,changed,fontOnly){
        var list=windows;windows=[];
        if(g.SceneManager&&g.SceneManager._scene&&g.SceneManager._scene._windowLayer)list=list.concat(g.SceneManager._scene._windowLayer.children||[]);
        list.filter(function(w,i){return list.indexOf(w)===i;}).forEach(function(w){try{if(w.visible&&typeof w.refresh==="function"&&w.refresh.length===0&&!(w instanceof g.Window_Message)&&(all||Object.keys(w._fusionTexts||{}).some(function(key){return changed&&changed[key];}))){w._fusionTexts=Object.create(null);w.refresh();}}catch(_){}});
        var message=g.SceneManager&&g.SceneManager._scene&&g.SceneManager._scene._messageWindow;
        if(!fontOnly&&message&&(message._textState||message.pause||(typeof message.isAnySubWindowActive==="function"&&message.isAnySubWindowActive()))&&g.$gameMessage&&rawAllText&&g.$gameMessage.isBusy()){
            var source=rawAllText.call(g.$gameMessage),wanted=messageText(source);
            var localized=message._fusionLocalizedPage;
            if(localized&&localized.raw===source){
                var plain=displayBoundary(localized.source),value=enabled?translated(plain):undefined;
                wanted=value===undefined?(enabled?message._fusionShownText:localized.source):value;
            }
            if(message._fusionShownText!==wanted){
                repaintMessageText(message,wanted);
            }
        }
        redraw();repaintMessageFont();
    }
    function disable(){enabled=false;singleLabels.clear();messageAhead=[];openingMessage=null;if(characters)characters.reset(false);characterFacts=Object.create(null);epoch++;queue=[];pending=Object.create(null);refresh(true);drawings.forEach(function(d){d.passive=true;});return {enabled:false,epoch:epoch};}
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
        if(q.op==="fontPreferences") {
            if(!customFont||!customFont.configure)throw new Error("Font switching unavailable");
            return customFont.configure(q).then(function(receipt){var active=enabled||fontIndependent();return Object.assign(receipt,{enabled:enabled,writebackPending:active,restorePending:active&&q.mode==='default',messageRedrawPending:active&&messageFontResult.messageRedrawPending,messageRedrawn:active&&messageFontResult.messageRedrawn});});
        }
        if(q.op==="translationPrepare") {enabled=false;singleLabels.clear();messageAhead=[];openingMessage=null;characterFacts=Object.create(null);epoch++;cache=Object.create(null);templates=Object.create(null);templateBuckets=Object.create(null);localizedIds=Object.create(null);localizedShells=Object.create(null);localizedManual=Object.create(null);outputs=Object.create(null);pending=Object.create(null);retry=Object.create(null);queue=[];return {enabled:false,epoch:epoch,localizedShells:true,liveScriptLookahead:hasEventMessages(),characterRuntimeContract:characters?characters.prepare(q):null};}
        if(q.op==="translationLocalizedShells"){
            if(q.epoch!==epoch||enabled)return {accepted:0,epoch:epoch};
            var accepted=0;
            (Array.isArray(q.entries)?q.entries:[]).slice(0,128).forEach(function(entry){
                if(!entry||!valid(entry.source)||!compatible(entry.source,entry.text))return;
                if(entry.manual&&!localizationWrapper(entry.source)){localizedManual[entry.source]=entry.text;accepted++;return;}
                if(!localizationWrapper(entry.source))return;
                localizedShells[entry.source]=entry.text;rememberLocalized(entry.source,entry.text);accepted++;
            });
            return {accepted:accepted,epoch:epoch};
        }
        if(q.op==="translationEnable") {if(!q.prepared){epoch++;cache=Object.create(null);templates=Object.create(null);templateBuckets=Object.create(null);localizedIds=Object.create(null);localizedShells=Object.create(null);localizedManual=Object.create(null);outputs=Object.create(null);pending=Object.create(null);retry=Object.create(null);queue=[];}enabled=true;if(install())refresh(true);return {enabled:true,epoch:epoch};}
        if(q.op==="translationDisable")return disable();
        if(q.op==="translationPoll"){if(enabled){submitSingleLabels();if(checkDrawings||Date.now()>=nextPassiveScan&&drawings.some(function(d){return d.passive;})){checkDrawings=false;nextPassiveScan=Date.now()+300;redraw();}var revision=hookRevision;if(install()&&hookRevision!==revision)refresh(true);if(g.$gameMessage&&rawAllText&&g.$gameMessage.isBusy())messageText(rawAllText.call(g.$gameMessage));else if(characters)characters.release('message');}var role=characters?characters.poll(q,compatible):{};return Object.assign({enabled:enabled,epoch:epoch,activeTextLanguage:activeTextLanguage(),texts:enabled?queue.splice(0,8):[],ahead:enabled?messageAhead:[]},role);}
        if(q.op==="translationRetry") {if(enabled&&q.epoch===epoch&&typeof q.source==="string"){delete pending[q.source];retry[q.source]=Date.now()+30000;}return {accepted:0};}
        if(q.op==="translationApply") {
            if((!enabled&&!q.prime)||q.epoch!==epoch)return {accepted:0,epoch:epoch,stale:true};var count=0,changed=Object.create(null),acceptedPairs=[];
            (Array.isArray(q.entries)?q.entries:[]).slice(0,256).forEach(function(entry){if(entry&&valid(entry.source)&&compatible(entry.source,entry.text)){var normalized=key(entry.source);cache[entry.source]=entry.text;cache[normalized]=key(entry.text);rememberLocalized(entry.source,entry.text);if(/\\[VNP]\[\d+\]|\\G\b/i.test(normalized))registerTemplate(normalized,key(entry.text));changed[entry.source]=changed[normalized]=true;outputs[entry.text]=true;delete pending[entry.source];delete pending[normalized];delete retry[entry.source];acceptedPairs.push({source:entry.source,text:entry.text});count++;}});
            acceptedPairs=acceptedPairs.map(function(pair){return {source:pair.source,text:cache[pair.source]};});
            queue=queue.filter(function(s){return !Object.prototype.hasOwnProperty.call(cache,s);});if(count&&enabled)refresh(false,changed);var receipt={accepted:count,epoch:epoch},proof=storedPairsHash(acceptedPairs);if(proof!==null)receipt.sourcePairsHash=proof;return receipt;
        }
        throw new Error("未知翻译操作。");
    }
    install();
    return {command:command,disable:disable,ensureInstalled:install,lookup:function(value){return translated(value)||"";},capture:text};
}
if(typeof window==="undefined"&&typeof module!=="undefined")module.exports=createFusionRpgTranslation;
