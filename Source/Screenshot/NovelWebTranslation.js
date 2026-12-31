/* Fusion desktop narrative adapters. Engine entry points are traced in the R2/R3
 * integration evidence. This is Fusion's bounded asynchronous implementation;
 * no MTool loader, evaluator, server or native payload is executed. */
function createFusionNovelTranslation(g, engine) {
    'use strict';
    let enabled=false, epoch=0, cache=new Map(), outputs=new Set(), pending=new Set(), queue=[], retry=new Map();
    let menuLabels=Object.create(null),menuHits=[],seenLabels=new Set();
    function receiveLabels(rows){
        menuLabels=Object.create(null);menuHits=[];seenLabels.clear();
        if(rows&&typeof rows==='object')for(const k of Object.keys(rows).slice(0,512)){
            if(k.length<=128&&typeof rows[k]==='string'&&rows[k]&&rows[k].length<=256)menuLabels[k]=rows[k];
        }
    }
    function menuLabel(source,record){
        if(!enabled||!source||source.length>128)return;
        const label=source.trim(),index=label.replace(/[！-～]/g,c=>String.fromCharCode(c.charCodeAt(0)-0xfee0)).toLowerCase();
        const translated=menuLabels[index];
        if(!translated)return;
        if(record&&!seenLabels.has(source)&&seenLabels.size<96){seenLabels.add(source);menuHits.push(source);}
        return source.slice(0,source.indexOf(label))+translated+source.slice(source.indexOf(label)+label.length);
    }
    const hooks=[], nodes=new Map(), attributes=new Map(), dirty=new Set(), settling=new Set();
    let observer=null, observedBody=null, installed=false, applied=0, walk=null, scanAgain=false;
    let watchedFonts=null;
    const fontLeases=new Map();
    let customFont=null;
    let nativeFontRevision=0,nativeFontConstructing=false;
    let staticTextRevision=0;
    const staticTextVersions=new WeakMap();
    // Some layout labels draw once, then leave the update list. Remember the
    // last draw, not a reference to all objects in the scene.
    const staticDraws=new Map();
    let drawingLabel=null;
    function repaintStaticLabels(changed){
        for(const [label,draw] of Array.from(staticDraws)){
            try{
                const obj=label.object;
                if(label.disposed||obj!==draw.obj||obj.disposed||obj.bitmap!==draw.bitmap||
                    obj.textRenderer!==draw.renderer||obj.text!==draw.value||label.text!==draw.text||
                    obj.bitmap.disposed||obj.behavior&&obj.behavior!==label){
                    staticDraws.delete(label);continue;
                }
                if(changed&&!changed.has(draw.source))continue;
                if(!changed&&!draw.translated)continue;
                label.redraw();
                staticTextVersions.set(label,staticTextRevision);
            }catch(_){staticDraws.delete(label);}
        }
    }
    const nativeFontCopies=new WeakMap(),nativeOwnedFonts=new WeakSet(),nativeTextVersions=new WeakMap();
    const characters=typeof createFusionCharacterRuntime==='function'?createFusionCharacterRuntime(()=>{refresh();pump();}):null;
    let speakers=new WeakMap();const characterNodes=new Map(), characterFacts=new Map();let characterSerial=0;
    let nativeSpeakers=new WeakMap();
    const nativePages=new Map();let nativeOwners=new WeakMap(),nativeMessages=new WeakMap();
    let nativeGlyphDepth=0;
    const fields=typeof createFusionFieldFormats==="function"?createFusionFieldFormats(s=>cache.get(key(s))):null;
    function ordinary(source){
        const input=key(source);
        if(cache.has(input))return key(cache.get(input));
        // Editors can append alignment spaces to a paragraph. Preserve them
        // on screen, but only reuse an exact, unpadded translation on a miss.
        if(engine==='vnmaker'&&/^[ \t]|[ \t]$/.test(input)){
            const body=input.replace(/^[ \t]+|[ \t]+$/g,'');
            if(body&&cache.has(body)){
                const start=input.indexOf(body);
                return input.slice(0,start)+key(cache.get(body))+input.slice(start+body.length);
            }
        }
    }
    function characterText(surface,source,identity){return characters?characters.render(surface,source,identity,()=>ordinary(source),()=>text(source)):text(source);}
    let currentLayer=null;
    // A paused script can advance or change scene. Retain only weakly
    // referenced page owners. Never apply old offsets to replacement nodes.
    let dormantPages=new WeakMap(),nextLines=[];
    // Tyrano's classic renderer replaces the nested glyph spans with each
    // append. A [resetfont] then moves current_span to a new sibling while
    // previous sentences remain visible. Own only layers seen by showMessage.
    const spokenLayers=new WeakSet();
    function messageOwner(layer){
        const p=layer&&layer.parentElement;
        if(!p||p.tagName!=='P'||!p.closest)return null;
        return p.closest('.message_inner');
    }
    function readableChild(child,plain){
        return child&&child.nodeType===1&&child.tagName==='SPAN'&&
            child.textContent===plain&&child.querySelector&&!child.querySelector('a,button,input,img,svg,canvas,ruby');
    }
    // Track a slot only while this same message element is being extended.
    // Never search for text elsewhere (history, hidden pages, later scenes).
    function bindSpan(el,row){
        const layer=row.layer;
        if(!messageOwner(layer)||!layer.childNodes||layer.childNodes.length>256||el===layer)return;
        const i=Array.prototype.indexOf.call(layer.childNodes,el);
        if(i>=0){row.slot=i;row.siblings=layer.childNodes.length;}
    }
    function rebindSpans(){
        for(const [el,row] of characterNodes){
            const layer=row.layer;
            if(row.slot===undefined||!layer||layer.isConnected===false||inside(layer,el)||
                layer.childNodes.length<=row.siblings||layer.childNodes.length>256)continue;
            const copy=layer.childNodes[row.slot];
            if(characterNodes.has(copy)||!readableChild(copy,row.shown))continue;
            characterNodes.delete(el);
            row.edits=null;row.finished=null;
            characterNodes.set(copy,row);
            bindSpan(copy,row);
            if(currentLayer===el)currentLayer=copy;
        }
    }
    function resumeLivePage(){
        const owner=g.TYRANO&&g.TYRANO.kag;
        if(!owner||!enabled)return;
        let layer;
        try{layer=nativeLayer(owner);}catch(_){return;}
        const ownerLayer=messageOwner(layer)||layer;
        const rows=ownerLayer&&dormantPages.get(ownerLayer);
        if(!rows)return;
        dormantPages.delete(ownerLayer);
        for(const entry of rows){
            const el=entry.element,row=entry.row;
            if(!pageVisible(el,row)||el.textContent!==entry.original||!entry.original||
                entry.original!==row.source.replace(/\n/g,'')||!inside(el,entry.first)||!inside(el,entry.last))continue;
            row.shown=row.source;row.finished=null;row.surface='tyrano-'+(++characterSerial);
            characterNodes.set(el,row);currentLayer=el;
            if(row.identity)characterText(row.surface,row.source,row.identity);else text(row.source);
        }
    }
    function rememberLivePage(){
        if(characterNodes.size)dormantPages=new WeakMap();
        for(const [element,row] of characterNodes){
            restoreCharacterNode(element,row);
            if(!pageVisible(element,row)||(row.kag.stat||{}).is_adding_text)continue;
            const parts=pageNodes(element).filter(p=>p.node);if(!parts.length)continue;
            const owner=messageOwner(row.layer)||row.layer;
            const list=dormantPages.get(owner)||[];
            list.push({element,row,first:parts[0].node,last:parts[parts.length-1].node,original:element.textContent});
            dormantPages.set(owner,list);
        }
        nextLines=[];
    }
    // Use already parsed, passive tokens only. A control transfer, conditional,
    // macro, choice or script ends the prediction window. Never evaluate pm.
    function tyranoAhead(owner,source){
        const f=owner.ftag,tags=f&&f.array_tag,index=f&&f.current_order_index;
        nextLines=[];
        if(!Array.isArray(tags)||!Number.isInteger(index)||index<0||index>=tags.length)return;
        const here=tags[index];
        if(!here||here.name!=='text'||!here.pm||here.pm.val!==source)return;
        let length=0;
        for(let i=index+1;i<tags.length&&i<=index+64&&nextLines.length<10;i++){
            const tag=tags[i],pm=tag&&tag.pm;
            if(!tag||pm&&pm.cond)break;
            if(['r','l','p','cm','ct','er','chara_ptext','font','resetfont','delay','resetdelay','wait'].includes(tag.name))continue;
            if(tag.name!=='text'||!pm||typeof pm.val!=='string')break;
            const value=pm.val;
            if(!valid(value)||value.length>800||/^[&%]|[<>]/.test(value)||(length+=value.length)>3200)break;
            if(value!==source&&!cache.has(key(value))&&!pending.has(key(value))&&!nextLines.includes(value))nextLines.push(value);
        }
    }
    function nativeLayer(owner){
        const layer=owner.getMessageInnerLayer&&owner.getMessageInnerLayer();
        const spans=layer&&layer.find&&layer.find('.current_span');
        return spans&&(spans.last?spans.last()[0]:spans[spans.length-1]);
    }
    function inside(element,node){
        if(element.contains)return element.contains(node);
        for(let p=node;p;p=p.parentElement)if(p===element)return true;
        return false;
    }
    function pageVisible(element,row){
        const stat=row.kag.stat||{};
        const active=nativeLayer(row.kag);
        if(stat.is_hide_message||element.isConnected===false||!active||!inside(row.layer,element))return false;
        if(active!==row.layer){
            const owner=messageOwner(active);
            if(!owner||messageOwner(row.layer)!==owner||active.parentElement!==row.layer.parentElement||
                !spokenLayers.has(row.layer))return false;
        }
        for(let p=element;p;p=p.parentElement)if(p.hidden||p.style&&(p.style.display==='none'||p.style.visibility==='hidden'))return false;
        return true;
    }
    function pageNodes(element){
        const doc=element.ownerDocument||g.document;
        if(!doc||!doc.createTreeWalker)return [];
        const walk=doc.createTreeWalker(element,5),parts=[];
        for(let n=walk.nextNode();n&&parts.length<12000;n=walk.nextNode()){
            if(!inside(element,n))continue;
            if(n.nodeType===1&&n.tagName==='BR')parts.push({br:true});
            if(n.nodeType!==3)continue;
            let ruby=false;
            for(let p=n.parentElement;p&&p!==element;p=p.parentElement)if(p.tagName==='RT'||p.tagName==='RP')ruby=true;
            parts.push({node:n,original:n.nodeValue,ruby});
        }
        return parts;
    }
    function restoreCharacterNode(element,row){
        if(row.edits)for(const edit of row.edits)if(edit.node.nodeValue===edit.value)edit.node.nodeValue=edit.original;
        row.edits=null;
    }
    function refreshCharacters(){
        rebindSpans();
        for(const [element,row] of characterNodes){
            if(!pageVisible(element,row)||element.textContent===""&&!(row.kag.stat||{}).is_adding_text){
                if(characters)characters.release(row.surface);
                restoreCharacterNode(element,row);characterNodes.delete(element);if(currentLayer===element)currentLayer=null;continue;
            }
            if(row.kag.stat&&row.kag.stat.is_adding_text)continue;
            if(element===row.layer&&messageOwner(element)&&readableChild(element.lastChild,row.shown)){
                // A build can create the entire glyph span after showMessage
                // returns. Transfer ownership only after exact text is present.
                const child=element.lastChild;
                characterNodes.delete(element);characterNodes.set(child,row);bindSpan(child,row);
                if(currentLayer===element)currentLayer=child;
                continue;
            }
            if(row.edits&&row.edits.some(edit=>!inside(element,edit.node)||edit.node.nodeValue!==edit.value)){
                restoreCharacterNode(element,row);characterNodes.delete(element);if(currentLayer===element)currentLayer=null;continue;
            }
            const first=row.finished==null;if(first)row.finished=Date.now();
            const wanted=row.identity?characterText(row.surface,row.source,row.identity):ordinary(row.source);
            if(first&&pages.length<512)pages.push({result:'observedFinish',text:row.source,ready:wanted!==undefined&&wanted!==row.source});
            if(first&&row.shown!==row.source&&!row.edits){
                // Cached translations were painted by the engine itself.
                // Remember a reversible representation without recreating
                // sprites, interrupting typewriter timing or losing ruby tags.
                const originalLines=row.source.split('\n'),renderedLines=row.shown.split('\n');
                const groups=[[]];
                for(const part of pageNodes(element)){if(part.br)groups.push([]);else groups[groups.length-1].push(part);}
                if(groups.length===renderedLines.length&&originalLines.length===groups.length&&groups.every((line,i)=>
                    line.every(part=>!part.ruby)&&line.map(p=>p.original).join('')===renderedLines[i]&&(!originalLines[i]||line.length))){
                    row.edits=[];
                    groups.forEach((line,i)=>line.forEach((p,n)=>row.edits.push({node:p.node,original:n?'':originalLines[i],value:p.original})));
                }
            }
            if(wanted===undefined||row.shown===wanted)continue;
            if(wanted===row.source){restoreCharacterNode(element,row);row.shown=row.source;continue;}
            if(row.edits)restoreCharacterNode(element,row);
            if(element.querySelector&&element.querySelector('a,button,input,img,svg,canvas'))continue;
            const parts=pageNodes(element),lines=[[]];
            for(const part of parts){if(part.br)lines.push([]);else lines[lines.length-1].push(part);}
            const actual=lines.map(line=>line.filter(part=>!part.ruby).map(part=>part.original).join('')).join('\n');
            if(actual!==row.source)continue;
            const values=wanted.split('\n');
            if(values.length>lines.length)values.splice(lines.length-1,Infinity,values.slice(lines.length-1).join('\n'));
            if(lines.some((line,i)=>values[i]&&!line.some(part=>!part.ruby)))continue;
            row.edits=[];
            lines.forEach((line,i)=>{
                let value=values[i]||'';
                for(const part of line){
                    const next=part.ruby?'':value;
                    if(!part.ruby)value='';
                    row.edits.push({node:part.node,original:part.original,value:next});
                    if(part.original!==next)part.node.nodeValue=next;
                }
            });
            row.shown=wanted;applied++;noteOpening(first?"readyAtFinish":"late",row.finished,false,row.source);
        }
    }
    customFont=typeof createFusionGameFontPolicy==='function'?createFusionGameFontPolicy(g,g.__fusionGameFontOptions,()=>{
        nativeFontRevision++;
        if(!enabled&&!fontIndependent())for(const element of Array.from(fontLeases.keys()))restoreFont(element);
        install();refresh();pump();if(engine==='vnmaker')refreshVnmakerFonts();
    }):null;
    function fontIndependent(){return !!(customFont&&customFont.independent&&customFont.independent());}
    function restoreFont(element){
        const lease=fontLeases.get(element);if(!lease)return;
        if(element.style&&element.style.getPropertyValue('font-family')===lease.owned&&element.style.getPropertyPriority('font-family')==='important'){
            if(lease.original)element.style.setProperty('font-family',lease.original,lease.priority);else element.style.removeProperty('font-family');
        }
        fontLeases.delete(element);
    }
    function applyFont(element,translated){
        const selected=(fontIndependent()||enabled&&translated)&&customFont&&customFont.family();
        if(!element||!element.style)return;
        if(!selected){restoreFont(element);return;}
        let lease=fontLeases.get(element);
        if(!lease||element.style.getPropertyValue('font-family')!==lease.owned||element.style.getPropertyPriority('font-family')!=='important'){
            if(!lease&&fontLeases.size>=4096)return;
            lease={original:element.style.getPropertyValue('font-family'),priority:element.style.getPropertyPriority('font-family')};
            fontLeases.set(element,lease);
        }
        // Set a CSS property rather than generating a stylesheet. Preserve all
        // authored sizes, styles and line boxes, and release only our own value.
        element.style.setProperty('font-family',JSON.stringify(selected),'important');lease.owned=element.style.getPropertyValue('font-family');
    }
    const key=s=>s.replace(/\r\n?/g,'\n');
    const valid=s=>typeof s==='string'&&s.trim().length>0&&s.length<=6000&&!s.includes('\0')&&/[A-Za-z\u00c0-\u2fff\u3040-\u9fff\uac00-\ud7af]/.test(s);
    const tokens=s=>s.match(/<\/?[A-Za-z][^>\r\n]{0,160}>|\[(?:[^\]\r\n]{1,160})\]|\{[^{}\r\n]{1,160}\}|%(?:\([A-Za-z_][A-Za-z_0-9]*\))?[sdif]|\\[A-Za-z]+(?:\[[^\]\r\n]*\])?/g)||[];
    function compatible(source,text){
        if(typeof text!=='string'||!text.trim()||text.length>12000||text.includes('\0')||text.includes('⟦RPG'))return false;
        const a=tokens(source),b=tokens(text);return a.length===b.length&&a.every((v,i)=>v===b[i]);
    }
    function text(source){
        if(!enabled||!valid(source))return source;
        if(characters&&characters.isOutput(source))return source;
        const normalized=key(source),answer=ordinary(normalized);
        if(answer!==undefined)return answer;
        // ChoiceScript appends a layout space after a paragraph. The offline
        // paragraph has no padding. Keep exact entries (and the DOM edges).
        if(engine==='choicescript'){
            const body=normalized.trim();
            if(body&&body!==normalized&&cache.has(body)){
                const left=/^\s*/.exec(normalized)[0].length;
                return normalized.slice(0,left)+key(cache.get(body))+normalized.slice(left+body.length);
            }
        }
        // A measurement wrapper can call a drawing wrapper with our result.
        // Never enqueue that translated output as a new source sentence.
        if(outputs.has(normalized))return source;
        const local=fields&&fields.render(normalized);if(typeof local==="string")return local;
        if(!pending.has(normalized)&&pending.size<4096&&(!retry.has(normalized)||retry.get(normalized)<Date.now())){pending.add(normalized);queue.push(normalized);}
        return source;
    }
    function wrap(owner,name,make,fontAware){
        if(!owner||typeof owner[name]!=='function')return false;
        const previous=hooks.findIndex(h=>h.owner===owner&&h.name===name);
        if(previous>=0){const old=hooks[previous];if(owner[name]===old.replacement)return false;old.active=false;hooks.splice(previous,1);}
        const original=owner[name],wrapped=make(original),h={owner,name,original,active:true};
        h.replacement=function(){return (h.active&&(enabled||fontAware&&(fontIndependent()||engine==='vnmaker'&&nativeFontRevision>0))?wrapped:original).apply(this,arguments);};
        owner[name]=h.replacement;hooks.push(h);return true;
    }
    let nativeRedraw=null;
    function nativeSource(input){return typeof input==='string'?input:input&&input.defaultText;}
    function nativePageCurrent(renderer,page){
        const owner=page.owner,binding=page.binding;
        if(renderer.disposed===true||owner&&(owner.disposed===true||!owner.object||owner.object.textRenderer!==renderer))return false;
        if(page.restored){
            const saved=page.restored;
            if(renderer.object!==saved.object||renderer.allSprites!==saved.all||
                renderer.lines!==saved.lines||!renderer.isWaiting||renderer.waitForKey||
                renderer.line!==renderer.maxLines||renderer.maxLines!==saved.lines.length||
                saved.slots.some((s,i)=>s!==saved.all[i])||
                !Array.isArray(saved.object.messages)||saved.object.messages.length!==1||
                saved.object.messages[0]!==saved.entry||nativeSource(saved.entry.text)!==page.source)return false;
        }
        if(binding&&(nativeMessages.get(owner)!==binding||owner.object!==binding.object||
            nativeSource(binding.message)!==page.source||
            nativeSource(page.args[4])!==page.source))return false;
        return !page.role||nativeSpeakers.get(renderer)===page.role;
    }
    // The original parser has already handled the waits. Remove only that
    // instruction family. Reject other controls, empty lines and new tokens
    // formed by joining the two sides of a wait.
    function waitText(value){
        if(!value.includes('\\w['))return;
        const body=key(value.replace(/\\w\[\d{1,6}\]/g,''));
        if(body.includes('\\')||tokens(body).length)return;
        const lines=body.split('\n');
        if(lines.length<=64&&lines.every(line=>line.trim()))return {body,lines,next:0};
    }
    function waitTranslation(page,target){
        if(!target||target===page.source||!compatible(page.source,target))return;
        const text=waitText(target);
        if(text&&text.lines.length===page.wait.lines.length)return text.body;
    }
    // Accept a single run or each complete authored line drawn in order.
    // A suffix, missing line or overlapping boxes cannot certify a page.
    function observeWaitText(wait,value,y,height){
        wait.whole=value===wait.body;
        if(wait.whole||wait.lines.length===1||typeof value!=='string'||!value||
            !Number.isFinite(y)||!Number.isFinite(height)||height<=0){
            wait.next=0;return;
        }
        if(wait.next&&(y<wait.bottom||!wait.lines[wait.next].startsWith(value)))wait.next=0;
        if(value!==wait.lines[wait.next])return;
        wait.bottom=y+height;
        if(++wait.next===wait.lines.length){wait.whole=true;wait.next=0;}
    }
    // Only service the renderer's own complete, post-finish line repaint.
    // No text parser, command dispatcher, synthetic redraw or prefix rewrite.
    function lateLine(renderer,value){
        const page=nativePages.get(renderer);
        if(!page||nativeRedraw!==page||!page.finished||page.drawing||(page.applied&&!page.wait)||
            typeof value!=='string'||!value.trim())return;
        if(!nativePageCurrent(renderer,page))return;
        const source=page.source;
        if(page.wait&&value===page.wait.body){
            const target=page.role?characterText(page.role.surface,source,page.role.identity):ordinary(source);
            return waitTranslation(page,target);
        }
        if(/[\r\n\\]/.test(value)||tokens(value).length)return;
        if(source.indexOf(value)<0||source.indexOf(value)!==source.lastIndexOf(value))return;
        const at=source.indexOf(value),before=source.slice(0,at),after=source.slice(at+value.length);
        // The glyph run must be the entire visible body, with only intact,
        // non-printing author instructions at the edges of both sentences.
        const controls=/^(?:\\[A-Za-z]+(?:\[[^\]\\\r\n]*\])?)*$/;
        if(!(before||after)||!controls.test(before)||!controls.test(after))return;
        const target=page.role?characterText(page.role.surface,source,page.role.identity):ordinary(source);
        if(!target||target===source||!compatible(source,target)||!target.startsWith(before)||!target.endsWith(after))return;
        const body=target.slice(before.length,target.length-after.length);
        if(body.trim()&&!/[\r\n\\]/.test(body)&&!tokens(body).length)return body;
    }
    function argument(index,field,ink){return original=>function(){
        if(nativeGlyphDepth){
            const page=ink&&nativePages.get(this);
            if(nativeRedraw&&!field){
                const replacement=lateLine(this,arguments[index]);
                if(replacement!==undefined)arguments[index]=replacement;
            }
            const result=original.apply(this,arguments);
            if(page&&page.binding&&page.wait&&!page.repainting&&!page.applied)observeWaitText(page.wait,arguments[index],arguments[1],arguments[3]);
            return result;
        }
        if(ink)clearNativePage(this);
        const args=Array.prototype.slice.call(arguments),value=args[index];
        if(field&&value&&typeof value==='object'){
            const changed=text(value[field]);
            // Never put translated data into the engine's shared script/save object.
            if(changed!==value[field])args[index]=Object.assign(Object.create(Object.getPrototypeOf(value)),value,{[field]:changed});
        }else if(!field){
            // Static VN Maker controls can use the same localized records as
            // message boxes. Preserve keys and metadata on a temporary draw.
            const record=engine==='vnmaker'&&value&&typeof value==='object'&&!Array.isArray(value)&&
                Object.prototype.hasOwnProperty.call(value,'defaultText')&&typeof value.defaultText==='string'&&
                (Object.getPrototypeOf(value)===Object.prototype||Object.getPrototypeOf(value)===null);
            const source=record?value.defaultText:value;
            const replacement=text(source);
            if(index===4&&drawingLabel&&drawingLabel.renderer===this&&valid(source)){
                drawingLabel.source=key(source);
                drawingLabel.translated=replacement!==source;
            }
            args[index]=record?(replacement===source?value:Object.assign(Object.create(Object.getPrototypeOf(value)),value,{defaultText:replacement})):replacement;
            if(index===4&&engine==='vnmaker'&&replacement!==value&&typeof value==='string'&&value.includes('\n'))
                args[index]=wrappedBody(this,replacement,0);
        }
        return original.apply(this,args);
    };}
    let opening=null, openingHealth=null, openingKeep="", healthUntil=0, pages=[];
    const heldOpeningInputs=new Map(), usedOpeningInputs=new Set(), carriedOpeningInputs=new Set();
    let inputOwner=null, heldFrame=null;
    function inputFrames(){
        if(heldFrame!==null||!Array.from(heldOpeningInputs.values()).some(n=>n>=0))return;
        const frame=g.requestAnimationFrame||((fn)=>g.setTimeout(fn,16));
        heldFrame=frame.call(g,()=>{
            heldFrame=null;
            for(const [key,n] of heldOpeningInputs)if(n>=0)heldOpeningInputs.set(key,n+1);
            if(opening)opening.check();
            inputFrames();
        });
    }
    function observeDialogueInput(event){
        if(event.type==='blur'){heldOpeningInputs.clear();usedOpeningInputs.clear();carriedOpeningInputs.clear();return;}
        const mouse=event.type!=='keydown'&&event.type!=='keyup';
        const key=mouse?(event.button===2?'secondary':'pointer'):(event.code||event.key);
        let confirm=key!=='Escape'&&key!=='secondary';
        if(!mouse){
            const kag=g.TYRANO&&g.TYRANO.kag, mapping=kag&&kag.key_mouse&&kag.key_mouse.map_key;
            const configured=mapping&&(mapping[event.keyCode]||mapping[event.key]);
            const action=typeof configured==='object'&&configured?configured.action:configured;
            if(action)confirm=/^(?:ok|next)$/i.test(action);
            if(action?!/^(?:ok|next|cancel|close)$/i.test(action):!['Enter','NumpadEnter','Space',' ','Escape'].includes(key))return;
        }else if(event.button>0&&event.button!==2)return;
        if(event.target&&event.target.closest&&event.target.closest('input,textarea,select,button,a,[role="button"],.button_menu,.glink_button,[contenteditable="true"]'))return;
        const down=['keydown','mousedown','touchstart'].includes(event.type);
        const click=event.type==='click'||event.type==='contextmenu';
        if(down){
            if(!heldOpeningInputs.has(key)&&!event.repeat){
                usedOpeningInputs.delete(key);carriedOpeningInputs.delete(key);
                heldOpeningInputs.set(key,confirm?0:-1);inputFrames();
                if(opening){usedOpeningInputs.add(key);opening.check('newPress');}
            }
        }else if(!click)heldOpeningInputs.delete(key);
        // The engine saw the original down. Let its release handlers clear native key/hold state.
        if(!down&&!click&&carriedOpeningInputs.delete(key)&&event.type!=='touchend'){
            if(!mouse)usedOpeningInputs.delete(key);
            return;
        }
        if(usedOpeningInputs.has(key)){
            event.preventDefault();event.stopImmediatePropagation();
            if(click||(!mouse&&!down))usedOpeningInputs.delete(key);
        }else if(click&&opening){
            event.preventDefault();event.stopImmediatePropagation();opening.check('newPress');
        }
    }
    const dialogueEvents=['keydown','keyup','mousedown','mouseup','click','contextmenu','touchstart','touchend','blur'];
    function watchDialogueInput(enable){
        if(enable&&!inputOwner&&typeof g.addEventListener==='function'){
            inputOwner=g;
            dialogueEvents.forEach(type=>g.addEventListener(type,observeDialogueInput,true));
        }else if(!enable&&inputOwner){
            dialogueEvents.forEach(type=>inputOwner.removeEventListener(type,observeDialogueInput,true));
            inputOwner=null;heldOpeningInputs.clear();usedOpeningInputs.clear();carriedOpeningInputs.clear();
        }
    }
    function noteOpening(result,since,inherited,source){
        if(pages.length<512)pages.push({result,text:source,inherited:since!=null&&!!inherited,ms:since==null?-1:Math.round(Math.max(0,Date.now()-since))});
    }
    function skipDialogue(owner){
        const stat=owner.stat||{};
        return !!(stat.is_skip||stat.is_auto_skip||owner.key_mouse&&owner.key_mouse.is_holding_skip||
            Array.from(heldOpeningInputs.values()).some(n=>n>=24));
    }
    function tyrano(){
        const root=g.tyrano&&g.tyrano.plugin&&g.tyrano.plugin.kag;
        const live=g.TYRANO&&g.TYRANO.kag;
        for(const kag of [root,live]){
            if(!kag)continue;
            const tags=kag.ftag&&kag.ftag.master_tag;
            for(const tag of [kag.tag&&kag.tag.chara_ptext,tags&&tags.chara_ptext])wrap(tag,'start',original=>function(pm){
                const owner=this.kag||kag,id=pm&&pm.name,record=typeof id==='string'&&owner.stat&&owner.stat.charas&&owner.stat.charas[id];
                speakers.set(owner,record&&/^[A-Za-z_][A-Za-z_0-9]{0,79}$/.test(id)?{id:'tyrano:'+id,name:typeof record.jname==='string'?record.jname:id}:null);
                return original.apply(this,arguments);
            });
            for(const tag of [kag.tag&&kag.tag.text,tags&&tags.text])wrap(tag,'showMessage',original=>function(){
                const owner=this.kag||kag,stat=owner.stat||{};
                if(stat.is_script||stat.is_html)return original.apply(this,arguments);
                const args=Array.prototype.slice.call(arguments),native=args[0];
                // Only the authored presentation tags have an unambiguous visible source.
                const plain=typeof native==='string'?native.replace(/<r[tp]>[\s\S]*?<\/r[tp]>/gi,'').replace(/<br\s*\/?\s*>/gi,'\n').replace(/<\/?(?:ruby|rb)>/gi,''):native;
                const source=typeof plain==='string'&&plain.indexOf('<')<0?plain:native;
                // Newer Tyrano builds append a complete message in a child
                // span, then add a BR and another span for the next [r] line.
                // Keep earlier lines alive while the next one is revealing.
                if(enabled)tyranoAhead(owner,source);
                const previous=nativeLayer(owner),tail=previous&&previous.lastChild;
                const prior=messageOwner(previous)&&previous.childNodes?previous.childNodes.length:0;
                if(currentLayer){
                    const old=characterNodes.get(currentLayer);
                    if(old&&old.layer===currentLayer){
                        restoreCharacterNode(currentLayer,old);
                        if(characters)characters.release(old.surface);
                        characterNodes.delete(currentLayer);
                    }
                    currentLayer=null;
                }
                let identity=characters&&characters.active()&&valid(source)&&source.indexOf('<')<0?speakers.get(owner):null;
                if(identity){
                    const facts=characterFacts.get(identity.id)||[];identity=Object.assign({},identity,{evidence:facts.slice(-3)});
                    if(typeof source==='string'&&source.length<=600&&facts[facts.length-1]!==source&&(characterFacts.size<256||characterFacts.has(identity.id)))characterFacts.set(identity.id,facts.concat([source]).slice(-3));
                }
                const play=()=>{
                const surface='tyrano-'+(++characterSerial);
                const shown=identity?characterText(surface,source,identity):text(source);
                const plainBreaks=typeof native==='string'&&native.replace(/<br\s*\/?\s*>/gi,'\n')===source;
                const skip=enabled&&skipDialogue(owner),cached=shown!==source&&plainBreaks&&!/[<>]/.test(shown);
                if(skip)noteOpening(cached?'skipTranslated':'skipOriginal',null,false,source);
                args[0]=cached?(source===native?shown:shown.replace(/\r?\n/g,'<br>')):native;
                const result=original.apply(this,args);
                const layer=nativeLayer(owner),last=layer&&layer.lastChild;
                const classic=messageOwner(layer);
                if(classic){
                    spokenLayers.add(layer);
                    if(layer===previous&&prior)rebindSpans();
                }
                let priorSibling=last&&last.previousSibling;
                for(let n=0;priorSibling&&priorSibling!==tail&&priorSibling.tagName==='BR'&&n<32;n++)priorSibling=priorSibling.previousSibling;
                const child=last&&last!==tail&&last.nodeType===1&&last.tagName==='SPAN'&&last.parentElement===layer&&
                    ((priorSibling||null)===(layer===previous&&tail||null)||
                     (classic&&layer===previous&&prior&&layer.childNodes.length>prior))&&
                    (last.textContent===(cached?shown:source).replace(/\n/g,'')||!last.textContent&&stat.is_adding_text);
                const element=child?last:layer;
                if(element&&valid(source)&&source.indexOf('<')<0&&characterNodes.size<128){
                    characterNodes.set(element,{layer,surface,source,identity,kag:owner,edits:null,shown:cached?shown:source,finished:null});currentLayer=element;
                    bindSpan(element,characterNodes.get(element));
                    refreshCharacters();
                    if(!cached && owner.stat && owner.stat.is_adding_text && g.requestAnimationFrame){
                        const row=characterNodes.get(element);
                        const afterPaint=()=>{
                            if(!enabled||!row||characterNodes.get(element)!==row)return;
                            if(owner.stat.is_adding_text)g.requestAnimationFrame(afterPaint);
                            else refreshCharacters();
                        };
                        g.requestAnimationFrame(afterPaint);
                    }
                }else if(characters)characters.release(surface);
                return result;
                };
                return play();
            });
            for(const name of ['mtext','ptext','glink','p_notify']){
                const tag=tags&&tags[name]||kag.tag&&kag.tag[name];
                wrap(tag,'start',original=>function(pm){
                    if(!pm||typeof pm!=='object')return original.apply(this,arguments);
                    const args=Array.prototype.slice.call(arguments),copy=Object.assign({},pm);
                    // Keep glink's source in the actual control. The managed
                    // DOM text node can then be restored on disable or when
                    // the user removes a pack. Never change a choice target.
                    if(name==='glink'&&g.document&&g.MutationObserver){
                        if(typeof copy.text==='string'&&!menuLabel(copy.text,false))text(copy.text);
                    }else if(typeof copy.text==='string'){
                        const replacement=text(copy.text);
                        if(name!=='p_notify'||!/[<>]/.test(replacement))copy.text=replacement;
                    }
                    args[0]=copy;return original.apply(this,args);
                });
            }
        }
        return hooks.length>0;
    }
    function clearNativePage(renderer){
        const page=nativePages.get(renderer);
        if(page&&!page.drawing)nativePages.delete(renderer);
    }
    // Some VN Maker renderers append a fresh set of sprites and reset the
    // message cursor/wait flags on every immediate draw. Never restart the
    // live message to replace an already completed line.
    function paintNativePage(renderer,page,args){
        if(!Array.isArray(renderer.allSprites)&&!Array.isArray(renderer.sprites)){
            renderer.drawFormattedTextImmediately.apply(renderer,args);
            return true;
        }
        const old=renderer.sprites,all=renderer.allSprites;
        if(!page.origin||!Array.isArray(old)||!old.length||!Array.isArray(all)||
            !old.every(s=>all.includes(s)&&s&&s.bitmap&&typeof s.bitmap.clear==='function'))return false;
        // Let the engine lay out the complete translation, including wrapping,
        // on a separate cursor. The engine still owns and clears every sprite.
        const layer=Object.create(renderer);
        Object.assign(layer,page.origin,{sprites:[],allSprites:[],lines:[],currentSprite:null,
            isWaiting:false,waitForKey:false,waitCounter:0,customObjects:[]});
        nativePages.set(layer,page);
        let attached=false;
        try{
            layer.drawFormattedTextImmediately.apply(layer,args);
            if(!layer.sprites.length||layer.isRunning||!layer.sprites.every(s=>s&&s.bitmap&&
                layer.allSprites.includes(s)&&!all.includes(s))||renderer.sprites!==old||
                nativePages.get(renderer)!==page||!nativePageCurrent(renderer,page))return false;
            renderer.allSprites=all.concat(layer.allSprites);
            attached=true;
            for(const sprite of old)sprite.bitmap.clear();
            return true;
        }finally{
            nativePages.delete(layer);
            if(!attached&&typeof layer.clearAllSprites==='function'&&Array.isArray(layer.allSprites)&&
                layer.allSprites.every(s=>!all.includes(s)))layer.clearAllSprites();
        }
    }
    // Some saves reconstruct bitmaps directly, without addMessage or finish.
    // Only accept a whole, plain message which is already waiting for input.
    function plainNativeLines(lines,source){
        if(!Array.isArray(lines)||!lines.length||lines.length>64)return false;
        let rendered='';
        for(const line of lines){
            if(!line||!Array.isArray(line.content))return false;
            for(const part of line.content){
                if(!part||part.code!=null||typeof part.value!=='string')return false;
                rendered+=part.value;
            }
        }
        return rendered.replace(/\s/g,'')===source.replace(/\s/g,'');
    }
    function restoredNativePage(renderer){
        const object=renderer.object,messages=object&&object.messages;
        if(!Array.isArray(messages)||messages.length!==1||!messages[0]||
            renderer.isWaiting!==true||renderer.waitForKey||renderer.line!==renderer.maxLines||
            typeof renderer.calculateLines!=='function'||typeof renderer.createBitmap!=='function'||
            typeof renderer.drawLineContent!=='function'||nativePages.size>=512)return;
        const entry=messages[0],source=nativeSource(entry.text),lines=renderer.lines,all=renderer.allSprites;
        if(!valid(source)||tokens(source).length||source.includes('\\')||!plainNativeLines(lines,source)||
            !Array.isArray(all)||all.length<lines.length||renderer.maxLines!==lines.length)return;
        nativePages.set(renderer,{source,finished:true,restored:{object,entry,lines,all,slots:all.slice(0,lines.length)}});
        text(source);
        refreshNativePages();
    }
    function paintRestoredPage(renderer,page,target){
        const {all,lines,slots}=page.restored,layer=Object.create(renderer);
        if(!plainNativeLines(lines,page.source))return false;
        if(!slots.every(s=>s&&!s.disposed&&s.bitmap&&typeof s.bitmap.clear==='function'))return false;
        const bitmaps=[];
        nativeGlyphDepth++;
        try{
            const translated=layoutMessage(layer,true,layer.calculateLines,[target,true,0]);
            // Never add or remove serialized sprites. Keep the original when
            // the restored layout has insufficient space for this language.
            if(!plainNativeLines(translated,target)||translated.length>slots.length)return false;
            for(const line of translated){
                const bitmap=layer.createBitmap(line);
                bitmaps.push(bitmap);
                layer.drawLineContent(line,bitmap,-1);
            }
            if(nativePages.get(renderer)!==page||!nativePageCurrent(renderer,page))return false;
            const previous=slots.map(s=>s.bitmap);
            for(let i=0;i<slots.length;i++){
                if(i<bitmaps.length)slots[i].bitmap=bitmaps[i];
                else slots[i].bitmap.clear();
            }
            const count=bitmaps.length;
            bitmaps.length=0;
            for(const old of new Set(previous.slice(0,count))){
                if(typeof old.dispose==='function'&&!all.some(s=>s&&s.bitmap===old))old.dispose();
            }
            return true;
        }finally{
            nativeGlyphDepth--;
            for(const b of bitmaps)if(b&&typeof b.dispose==='function'&&!all.some(s=>s&&s.bitmap===b))b.dispose();
        }
    }
    function refreshNativePages(){
        for(const [renderer,page] of nativePages){
            if(!page.finished||page.drawing||page.applied)continue;
            if(!nativePageCurrent(renderer,page)){nativePages.delete(renderer);continue;}
            const value=page.role?characterText(page.role.surface,page.source,page.role.identity):ordinary(page.source);
            // Repainting plain glyphs is side-effect free. Authored commands,
            // sounds and pauses remain with the original native message pass.
            if(!value||value===page.source||(!page.restored&&typeof renderer.drawFormattedTextImmediately!=='function'))continue;
            let plain=value;
            if(page.wait){
                if(!page.binding||!page.wait.whole)continue;
                plain=waitTranslation(page,value);
                if(!plain)continue;
            }else if(tokens(page.source).length||tokens(value).length||/[\\]/.test(page.source+value))continue;
            if(page.restored){
                page.drawing=page.repainting=true;
                try{page.applied=paintRestoredPage(renderer,page,plain);}
                catch(_){/* Preserve native content if the layout API differs. */}
                finally{page.drawing=page.repainting=false;nativePages.delete(renderer);}
                continue;
            }
            const args=page.args.slice(),input=args[4];
            args[4]=typeof input==='string'?plain:Object.assign(Object.create(Object.getPrototypeOf(input)),input,{defaultText:plain});
            page.drawing=page.repainting=true;
            try{page.applied=paintNativePage(renderer,page,args);}
            catch(_){nativePages.delete(renderer);}
            finally{page.drawing=page.repainting=false;}
        }
    }
    // Only insert layout breaks in the drawing copy. Keep authored line
    // breaks and never pass a partial message back through the dictionary.
    // Some older engines loop in their own CJK wrapper on zero-width fields.
    function wrappedBody(renderer,value,extra){
        const font=renderer.font,box=renderer.object&&renderer.object.dstRect;
        const limit=box&&box.width-2*(renderer.padding||0);
        if(!Number.isFinite(limit)||limit<32||!font||typeof font.measureTextPlain!=='function'||
           typeof value!=='string'||value.length>6000||tokens(value).length||value.includes('\\')||
           !/[\u3040-\u30ff\u3400-\u9fff\uac00-\ud7a3]/.test(value)||
           /[\ud800-\udfff\u200d\ufe0f\u0300-\u036f]/.test(value))return value;
        let line='',result='',used=Number.isFinite(extra)?extra:0;
        // A native line containing an explicit break can charge a space
        // both for that break and for the following word separator.
        const gap=renderer.spaceSize&&renderer.spaceSize.width;
        const reserve=2+(Number.isFinite(gap)&&gap>0?2*gap:0);
        if(limit<=reserve)return value;
        const widths=new Map();
        for(const ch of value){
            if(ch==='\n'){result+=line+'\n';line='';used=0;continue;}
            if(!widths.has(ch)){
                const size=font.measureTextPlain(ch);
                if(!size||!Number.isFinite(size.width)||size.width<0||size.width>limit)return value;
                widths.set(ch,size.width);
            }
            const width=widths.get(ch);
            if(line&&used+width>limit-reserve){
                let tail='';
                if(line.length>1&&(/[，。、：？！；）」』】》]/.test(ch)||/[（「『【《]$/.test(line))){
                    tail=line.slice(-1);line=line.slice(0,-1);
                }
                result+=line+'\n';line=tail;used=widths.get(tail)||0;
            }
            line+=ch;used+=width;
        }
        return result+line;
    }
    let translatedRenderer=null;
    function layoutMessage(renderer,translated,draw,args){
        const previous=translatedRenderer;
        translatedRenderer=translated?renderer:null;
        try{return draw.apply(renderer,args);}
        finally{translatedRenderer=previous;}
    }
    function vnmaker(){
        const TextRenderer=g.Component_TextRenderer||(g.gs&&g.gs.Component_TextRenderer);
        const MessageRenderer=g.Component_MessageTextRenderer||(g.vn&&g.vn.Component_MessageTextRenderer)||(g.gs&&g.gs.Component_MessageTextRenderer);
        const MessageBehavior=g.Component_MessageBehavior||(g.vn&&g.vn.Component_MessageBehavior)||(g.gs&&g.gs.Component_MessageBehavior);
        const p=TextRenderer&&TextRenderer.prototype,m=MessageRenderer&&MessageRenderer.prototype,b=MessageBehavior&&MessageBehavior.prototype;
        wrap(p,'measureText',argument(0));wrap(p,'drawText',argument(4,null,true));
        wrap(p,'drawFormattedText',argument(4));
        wrap(b,'addMessage',original=>function(message,character){
            const renderer=this.object&&this.object.textRenderer;clearNativePage(renderer);releaseVnmakerSpeaker(renderer);
            // A behavior can switch renderers and later reuse an old one.
            // Keep the addMessage identity even when the text is repeated.
            const binding={message,source:nativeSource(message),object:this.object,behavior:this};
            nativeMessages.set(this,binding);
            if(renderer&&typeof renderer==='object')nativeOwners.set(renderer,binding);
            if(renderer&&characters&&characters.active()&&valid(message)){
                const identity=vnmakerIdentity(character);
                if(identity){
                    const facts=characterFacts.get(identity.id)||[];
                    identity.evidence=facts.slice(-3);
                    if(message.length<=600&&(characterFacts.size<256||characterFacts.has(identity.id)))characterFacts.set(identity.id,facts.concat([message]).slice(-3));
                    nativeSpeakers.set(renderer,{surface:'vnmaker-'+(++characterSerial),source:message,identity,behavior:this,adding:true,rendering:0});
                }
            }
            // Keep native source and database records untouched. Only the
            // renderer's own complete message argument may receive a variant.
            try{return original.apply(this,arguments);}catch(error){nativeMessages.delete(this);nativeOwners.delete(renderer);clearNativePage(renderer);const row=nativeSpeakers.get(renderer);if(row)row.adding=false;releaseVnmakerSpeaker(renderer);throw error;}
            finally{const row=nativeSpeakers.get(renderer);if(row)row.adding=false;}
        });
        for(const name of ['clear','close','dispose','restoreMessages'])wrap(b,name,original=>function(){const renderer=this.object&&this.object.textRenderer;nativeMessages.delete(this);nativeOwners.delete(renderer);clearNativePage(renderer);releaseVnmakerSpeaker(renderer);return original.apply(this,arguments);});
        for(const name of ['clear','dispose'])wrap(m,name,original=>function(){nativeOwners.delete(this);clearNativePage(this);releaseVnmakerSpeaker(this);return original.apply(this,arguments);});
        for(const name of ['drawNext','drawLineContent'])wrap(m,name,original=>function(){
            const prior=nativeRedraw;
            nativeRedraw=!nativeGlyphDepth&&name==='drawLineContent'?nativePages.get(this):null;
            nativeGlyphDepth++;
            try{return original.apply(this,arguments);}finally{nativeGlyphDepth--;nativeRedraw=prior;}
        });
        // The save stores the original message and *one sprite per line*.
        // Allocate at least its original number of lines, even for a much
        // shorter translation. Reuse native space metrics, never pad the
        // message string or touch the script / serialized text.
        let restoring=null;
        if(p&&typeof p.calculateLines==='function')wrap(p,'calculateLines',original=>function(input,wrapWords,start){
            if(restoring&&restoring.renderer===this&&input===restoring.source&&
                restoring.slots===this.allSprites&&restoring.count===this.allSprites.length&&
                restoring.lines===this.lines&&restoring.count===this.lines.length){
                // These slots also retain the positions of the *saved*
                // lines. Rebuilding with a different line count clips text.
                restoring.used=true;
                return restoring.lines;
            }
            const args=Array.prototype.slice.call(arguments);
            if(translatedRenderer===this)args[0]=wrappedBody(this,input,start);
            const lines=original.apply(this,args),page=nativePages.get(this);
            if(!page||page.repainting||!page.applied||!page.drawing||!page.source||
                translatedRenderer!==this||input===page.source||!Array.isArray(lines)||
                !lines.length||lines.length>64||!Array.isArray(this.allSprites)||
                typeof this.onDataBundleRestore!=='function'||typeof this.createSprites!=='function'||
                tokens(page.source).length||page.source.includes('\\')||!plainNativeLines(lines,input))return lines;
            const scratch=Object.create(this),saved=translatedRenderer;
            translatedRenderer=null;
            try{
                const baseline=original.call(scratch,page.source,true,start);
                if(!plainNativeLines(baseline,page.source)||baseline.length<=lines.length)return lines;
                const filled=lines.slice();
                while(filled.length<baseline.length){
                    // Some releases skip font initialization for whitespace
                    // or unwrapped tokens. Obtain a complete native token
                    // and blank only its glyph, preserving the font snapshot.
                    const empty=original.call(scratch,'.',true,0);
                    if(!Array.isArray(empty)||empty.length!==1||!plainNativeLines(empty,'.'))return lines;
                    for(const part of empty[0].content)part.value=' ';
                    filled.push(empty[0]);
                }
                return filled;
            }finally{translatedRenderer=saved;}
        });
        wrap(m,'onDataBundleRestore',original=>function(){
            clearNativePage(this);
            const prior=restoring;
            restoring=null;
            try{
                const messages=this.object&&this.object.messages;
                if(this.isWaiting===true&&!this.waitForKey&&this.line===this.maxLines&&
                    Array.isArray(messages)&&messages.length===1&&messages[0]&&
                    Array.isArray(this.lines)&&Array.isArray(this.allSprites)&&
                    this.maxLines===this.lines.length&&this.maxLines===this.allSprites.length){
                    const source=nativeSource(messages[0].text),target=valid(source)&&ordinary(source);
                    if(target&&target!==source&&target===nativeSource(this.message)&&
                        !tokens(source).length&&!tokens(target).length&&!/\\/.test(source+target)&&
                        plainNativeLines(this.lines,target))
                        restoring={renderer:this,source,lines:this.lines,slots:this.allSprites,count:this.maxLines};
                }
            }catch(_){restoring=null;}
            try{
                const result=original.apply(this,arguments);
                if(!restoring||!restoring.used){
                    try{restoredNativePage(this);}catch(_){nativePages.delete(this);}
                }
                return result;
            }finally{restoring=prior;}
        });
        wrap(m,'finish',original=>function(){
            const page=nativePages.get(this);
            // A synchronous helper must not finish the script a second time.
            if(page&&page.repainting)return;
            const result=original.apply(this,arguments);
            if(page&&nativePages.get(this)===page){page.finished=true;refreshNativePages();}
            return result;
        });
        wrap(m,'drawFormattedTextImmediately',original=>function(){
            const page=nativePages.get(this),args=Array.prototype.slice.call(arguments);
            if(page&&page.drawing){nativeGlyphDepth++;try{return layoutMessage(this,page.repainting||page.applied,original,args);}finally{nativeGlyphDepth--;}}
            if(!nativeGlyphDepth)clearNativePage(this);
            const value=args[4],source=nativeSource(value);
            if(valid(source)){
                const translated=text(source);
                if(translated!==source)args[4]=typeof value==='string'?translated:Object.assign(Object.create(Object.getPrototypeOf(value)),value,{defaultText:translated});
            }
            nativeGlyphDepth++;
            let result;
            try{result=layoutMessage(this,args[4]!==value||translatedRenderer===this,original,args);}finally{nativeGlyphDepth--;}
            // A restored message can be drawn synchronously without finish().
            const restored=nativePages.get(this);
            if(restored&&restored.origin&&!restored.drawing&&!this.isRunning&&restored.source===source){
                restored.finished=true;
                refreshNativePages();
            }
            return result;
        });
        wrap(m,'drawFormattedText',original=>function(){
            const current=nativePages.get(this);
            if(current&&current.repainting)return original.apply(this,arguments);
            const args=Array.prototype.slice.call(arguments),value=args[4];
            const source=nativeSource(value),row=nativeSpeakers.get(this);
            const identity=row&&row.source===source&&row.behavior.object&&row.behavior.object.textRenderer===this?row.identity:null;
            const result=identity?characterText(row.surface,source,identity):text(source);
            if(typeof value==='string')args[4]=result;
            else if(value&&typeof source==='string'&&result!==source)args[4]=Object.assign(Object.create(Object.getPrototypeOf(value)),value,{defaultText:result});
            let page=null;
            if(valid(source)){
                if(nativePages.size>=512&&!nativePages.has(this))nativePages.delete(nativePages.keys().next().value);
                page={source,args:args.slice(),owner:row&&row.behavior,role:identity?row:null,drawing:true,applied:result!==source,finished:false};
                if(Number.isFinite(this.currentX)&&Number.isFinite(this.currentY))
                    page.origin={currentX:this.currentX,currentY:this.currentY};
                const active=nativeOwners.get(this);
                if(!page.applied&&active&&active.source===source&&nativeSource(active.message)===source){
                    page.owner=active.behavior;page.binding=active;
                }
                // Without a behavior we may still service the renderer's own
                // full post-finish repaint, never initiate a draw ourselves.
                if(!page.applied&&(!active||page.binding))page.wait=waitText(source);
                nativePages.set(this,page);
            }else clearNativePage(this);
            nativeOwners.delete(this);
            if(row)row.rendering++;
            nativeGlyphDepth++;
            try{return layoutMessage(this,result!==source,original,args);}finally{nativeGlyphDepth--;if(page){page.drawing=false;if(page.finished)refreshNativePages();}if(row)row.rendering--;}
        });
        vnmakerFonts();
        return hooks.length>0;
    }
    function releaseVnmakerSpeaker(renderer){
        if(!renderer)return;const row=nativeSpeakers.get(renderer);
        if(row&&(row.adding||row.rendering))return;
        if(row&&characters)characters.release(row.surface);nativeSpeakers.delete(renderer);
    }
    function vnmakerIdentity(character){
        if(!character||typeof character!=='object')return null;
        // Official DataManager.documentsByUid -> document.items.data. Match the
        // actual addMessage record object; names and sentence text are not IDs.
        const manager=g.DataManager||(g.gs&&g.gs.DataManager),documents=manager&&manager.documentsByUid;
        if(!documents||typeof documents!=='object')return null;
        let found=null;
        for(const uid of Object.keys(documents).slice(0,4096)){
            const doc=documents[uid];
            if(!/^[A-Za-z0-9]{32,64}$/.test(uid)||!doc||!doc.items||doc.items.data!==character||doc.uid!==undefined&&doc.uid!==uid)continue;
            if(found)return null;
            found={id:'vnmaker:'+uid,name:typeof character.name==='string'?character.name:uid};
        }
        return found;
    }
    function vnmakerFonts(){
        // Documented gs.Font API. Copies are presentation-only: the author's
        // font/name and serializable game objects are never replaced.
        const Behavior=g.Component_TextBehavior||(g.gs&&g.gs.Component_TextBehavior);
        const Message=g.Component_MessageBehavior||(g.vn&&g.vn.Component_MessageBehavior)||(g.gs&&g.gs.Component_MessageBehavior);
        const behavior=Behavior&&Behavior.prototype;
        wrap(behavior,'dispose',original=>function(){
            staticDraws.delete(this);return original.apply(this,arguments);
        });
        wrap(behavior,'redraw',original=>function(){
            staticDraws.delete(this);
            const obj=this.object;
            if(!obj||!obj.bitmap||!obj.textRenderer||this.disposed||
                (typeof Message==='function'&&this instanceof Message))return original.apply(this,arguments);
            const previous=drawingLabel;
            const draw={obj,bitmap:obj.bitmap,renderer:obj.textRenderer,value:obj.text,text:this.text};
            drawingLabel=draw;
            try{
                const result=original.apply(this,arguments);
                if(draw.source){
                    if(staticDraws.size>=512)staticDraws.delete(staticDraws.keys().next().value);
                    staticDraws.set(this,draw);
                }
                return result;
            }finally{drawingLabel=previous;}
        });
        wrap(behavior,'update',original=>function(){
            const result=original.apply(this,arguments);
            if(this.disposed===true||typeof this.refresh!=='function'||(typeof Message==='function'&&this instanceof Message))return result;
            const revision=staticTextVersions.get(this);
            if(nativeTextVersions.get(this)!==nativeFontRevision||revision!==staticTextRevision){
                staticTextVersions.set(this,staticTextRevision);
                nativeTextVersions.set(this,nativeFontRevision);
                // Coalesce replies at an engine update. Never replay message
                // commands, input or a typewriter to refresh static labels.
                try{this.refresh(true);}catch(_){}
            }
            return result;
        },true);
        const Font=g.gs&&g.gs.Font;
        if(typeof Font!=='function'||!Font.prototype||typeof Font.prototype.set!=='function')return;
        function fontCopy(font){
            const family=(enabled||fontIndependent())&&customFont&&customFont.family();
            if(!family||!font||nativeFontConstructing||nativeOwnedFonts.has(font))return font;
            const keys=['name','size','bold','italic','smallCaps','border','borderSize','shadow','shadowOffsetX','shadowOffsetY','underline','strikeThrough'];
            const signature=keys.map(k=>String(font[k])).join('|')+'|'+family+'|'+nativeFontRevision;
            let row=nativeFontCopies.get(font);
            if(!row||row.signature!==signature){
                let copy;nativeFontConstructing=true;
                try{copy=new Font(family,font.size);copy.set(font);copy.name=family;}finally{nativeFontConstructing=false;}
                if(copy.name!==family)throw Error('Font switching unavailable');
                nativeOwnedFonts.add(copy);row={copy,signature};nativeFontCopies.set(font,row);
            }
            // Colors are mutable engine objects. Keep their live value without
            // replacing size, spacing, effects or authored layout controls.
            for(const key of ['color','borderColor','shadowColor'])if(font[key]!==undefined)row.copy[key]=font[key];
            return row.copy;
        }
        for(const name of ['toString','measureChar','measureText','measureTextPlain'])wrap(Font.prototype,name,original=>function(){
            let target=this;try{target=fontCopy(this);}catch(_){return original.apply(this,arguments);}
            return original.apply(target,arguments);
        },true);

    }
    function refreshVnmakerFonts(){
        const Font=g.gs&&g.gs.Font,family=(enabled||fontIndependent())&&customFont&&customFont.family();
        if(family){
            nativeFontConstructing=true;
            try{const probe=new Font(family,16);if(probe.name!==family)throw Error('Font switching unavailable');}finally{nativeFontConstructing=false;}
        }
        const manager=g.gs&&g.gs.ObjectManager&&g.gs.ObjectManager.current;
        const objects=manager&&manager.objects,Behavior=g.Component_TextBehavior||(g.gs&&g.gs.Component_TextBehavior);
        if(!Array.isArray(objects)||typeof Behavior!=='function')return;
        for(const object of objects.slice(0,512)){
            const behavior=object&&object.behavior;
            if(behavior instanceof Behavior&&behavior.disposed!==true&&typeof behavior.refresh==='function'){
                behavior.refresh(true);nativeTextVersions.set(behavior,nativeFontRevision);
            }
        }
    }
    function eligibleElement(element){
        if(!element||element.isConnected===false)return false;
        for(let p=element;p;p=p.parentElement){
            if(/^(SCRIPT|STYLE|NOSCRIPT|INPUT|TEXTAREA|SELECT|OPTION|CODE|PRE|KBD|SAMP|SVG|CANVAS)$/.test(p.tagName)||p.isContentEditable)return false;
            if(p.getAttribute&&/^(textbox|combobox)$/.test(p.getAttribute('role')||''))return false;
            if(p.getAttribute&&((p.getAttribute('translate')||'').toLowerCase()==='no'||p.getAttribute('data-fusion-original')==='true'))return false;
        }
        return true;
    }
    function inputGlyph(node){
        const s=(node.nodeValue||'').trim(),parent=node.parentElement;
        // Tyrano may render each glyph in its own animated span. showMessage
        // already supplies the complete sentence; these spans are not labels.
        if(engine==='tyrano'&&s.length===1&&parent&&hooks.some(h=>h.active&&h.name==='showMessage')){
            if(parent.closest&&parent.closest('.current_span'))return true;
            // An inactive font span is no longer .current_span. Its letters
            // have already been submitted with the full sentence.
            for(let p=parent;p&&p.tagName==='SPAN';p=p.parentElement)if(spokenLayers.has(p))return true;
        }
        if(!/^[A-Za-z0-9]$/.test(s))return false;
        for(let p=node.parentElement;p;p=p.parentElement){
            if(!p.getAttribute)continue;
            const keys=p.getAttribute('aria-keyshortcuts')||p.getAttribute('data-key')||p.getAttribute('data-keycode')||'';
            if(keys.split(/[+\s]+/).some(k=>k.toLowerCase()===s.toLowerCase()))return true;
            if(p.tagName==='BUTTON'&&p.getAttribute('value')===s)return true;
        }
        return false;
    }
    const eligible=node=>node&&node.nodeType===3&&eligibleElement(node.parentElement)&&!inputGlyph(node)&&!Array.from(characterNodes.keys()).some(element=>inside(element,node));
    function engineRevealing(node){
        const kag=g.TYRANO&&g.TYRANO.kag,stat=kag&&kag.stat,p=node.parentElement;
        return engine==='tyrano'&&stat&&stat.is_adding_text&&p&&p.closest&&p.closest('.current_span');
    }
    function restoreAttributes(element,records){
        for(const [name,r] of records)if(element.getAttribute(name)===r.shown&&r.shown!==r.source)element.setAttribute(name,r.source);
    }
    function applyAttributes(element){
        let records=attributes.get(element);
        if(!eligibleElement(element)){if(records)restoreAttributes(element,records);attributes.delete(element);return;}
        if(!records)records=new Map();
        // Only display/accessibility labels. Values, IDs, keys and actions remain engine-owned.
        for(const name of ['title','aria-label']){
            const actual=element.getAttribute(name);let r=records.get(name);
            if(!valid(actual)){records.delete(name);continue;}
            if(!r||actual!==r.shown){r={source:actual,shown:actual};records.set(name,r);}
            const wanted=text(r.source);if(wanted!==actual){element.setAttribute(name,wanted);r.shown=wanted;applied++;}
        }
        if(records.size)attributes.set(element,records);else attributes.delete(element);
    }
    function applyNode(node,complete){
        if(node.nodeType===1){applyAttributes(node);return;}
        let r=nodes.get(node);
        if(!eligible(node)){
            if(r&&node.nodeValue===r.shown&&r.shown!==r.source)node.nodeValue=r.source;
            restoreFont(node.parentElement);
            nodes.delete(node);settling.delete(node);return;
        }
        const actual=node.nodeValue,now=Date.now();
        if(!r||actual!==r.shown){
            // Successive prefixes belong to one reveal, not separate sentences.
            // Do not replace them with cached partial translations mid-animation.
            const growing=r&&r.source&&actual.length>r.source.length&&actual.startsWith(r.source);
            const wait=!complete&&(growing||/^[A-Za-z]$/.test(actual.trim()))?now+240:0;
            r={source:actual,shown:actual,until:wait};
            if(valid(actual))nodes.set(node,r);else{nodes.delete(node);settling.delete(node);return;}
        }
        if(engineRevealing(node)){r.until=now+240;settling.add(node);return;}
        if(r.until>now){settling.add(node);return;}settling.delete(node);
        const parent=node.parentElement;
        const menu=parent && parent.closest && parent.closest('button,[role="button"],[role="menuitem"],[role="tab"]'+(engine==='tyrano'?',.glink_button':''));
        let wanted;
        if(menu&&!cache.has(key(r.source)))wanted=menuLabel(r.source,true);
        if(wanted===undefined && menu && !cache.has(key(r.source)) && !outputs.has(key(r.source)) && typeof fusionMenuParts==="function"){
            const parts=fusionMenuParts(r.source,part=>cache.get(key(part)));
            if(parts){wanted=parts.value;if(!parts.complete)text(r.source);}
        }
        if(wanted===undefined)wanted=text(r.source);
        if(wanted!==actual){node.nodeValue=wanted;r.shown=wanted;applied++;}
        applyFont(node.parentElement,wanted!==r.source||outputs.has(key(wanted)));
    }
    function requestScan(){if(!enabled&&!fontIndependent())return;if(walk)scanAgain=true;else if(g.document&&g.document.body){dirty.add(g.document.body);walk=g.document.createTreeWalker(g.document.body,5);}}
    function dom(){
        if(!g.document||!g.document.body||!g.MutationObserver)return false;
        if(observedBody!==g.document.body){
            if(observer)observer.disconnect();walk=null;scanAgain=false;observedBody=g.document.body;
            observer=new g.MutationObserver(changes=>{
                for(const c of changes){
                    if(c.type==='characterData'||c.type==='attributes')dirty.add(c.target);
                    if(c.type==='attributes'&&['translate','data-fusion-original','contenteditable','role','aria-keyshortcuts','data-key','data-keycode','value'].includes(c.attributeName))requestScan();
                    else if(c.type==='childList')requestScan();
                    if(dirty.size>4096){dirty.clear();requestScan();break;}
                }
            });
            observer.observe(g.document.body,{subtree:true,childList:true,characterData:true,attributes:true,attributeFilter:['title','aria-label','translate','data-fusion-original','contenteditable','role','aria-keyshortcuts','data-key','data-keycode','value']});requestScan();
        }
        if(!watchedFonts&&g.document.fonts&&g.document.fonts.addEventListener){
            watchedFonts=g.document.fonts;watchedFonts.addEventListener('loadingdone',refresh);
            const generation=epoch;if(watchedFonts.ready)watchedFonts.ready.then(()=>{if((enabled||fontIndependent())&&epoch===generation)refresh();},()=>{});
        }
        return true;
    }
    function refresh(){
        if(enabled&&engine==='vnmaker')refreshNativePages();
        for(const node of nodes.keys())dirty.add(node);
        for(const node of attributes.keys())dirty.add(node);
        if(engine==='choicescript'||engine==='tyrano')requestScan();
    }
    function pump(){
        if(!enabled&&!fontIndependent())return;
        if(enabled)refreshCharacters();
        for(const node of settling){const r=nodes.get(node);if(!r||node.isConnected===false){settling.delete(node);continue;}if(r.until<=Date.now())dirty.add(node);}
        let count=0;
        for(const node of dirty){dirty.delete(node);applyNode(node);if(++count>=256)break;}
        while(walk&&count++<512){const node=walk.nextNode();if(!node){walk=null;if(scanAgain){scanAgain=false;requestScan();}break;}applyNode(node);}
        // Detached scenes must not keep a strong reference or consume the next page's budget.
        for(const [node,r] of nodes)if(node.isConnected===false){if(node.nodeValue===r.shown)node.nodeValue=r.source;nodes.delete(node);settling.delete(node);}
        for(const [node,records] of attributes)if(node.isConnected===false){restoreAttributes(node,records);attributes.delete(node);}
        for(const element of fontLeases.keys())if(element.isConnected===false)restoreFont(element);
    }
    function install(){
        if(!enabled&&!fontIndependent())return false;
        if(engine==='tyrano'&&enabled)watchDialogueInput(true);
        const hooked=engine==='vnmaker'?vnmaker():engine==='tyrano'?tyrano():false;
        if(engine==='choicescript')wrap(g,'printx',original=>function(message,parent){
            const container=parent||g.document&&g.document.getElementById('text');
            const prior=container&&container.lastChild;
            const result=original.apply(this,arguments);
            // ChoiceScript appends its completed, parsed paragraph to the DOM.
            // Translate text nodes after parsing so markup never becomes input HTML.
            if(container&&g.document&&g.document.createTreeWalker){
                for(let child=prior?prior.nextSibling:container.firstChild;child;child=child.nextSibling){
                    if(child.nodeType===3)applyNode(child,true);
                    else if(child.nodeType===1){
                        const tree=g.document.createTreeWalker(child,4);
                        for(let node=tree.nextNode();node;node=tree.nextNode())applyNode(node,true);
                    }
                }
            }
            return result;
        });
        const page=(engine==='choicescript'||engine==='tyrano')&&dom();installed=!!(hooked||page);pump();return installed;
    }
    function restore(){
        enabled=false;receiveLabels(null);repaintStaticLabels(null);staticDraws.clear();nativePages.clear();nativeOwners=new WeakMap();nativeMessages=new WeakMap();
        watchDialogueInput(false);
        if(opening)opening.release(true);
        if(engine==='vnmaker')refreshVnmakerFonts();
        rememberLivePage();characterNodes.clear();currentLayer=null;characterFacts.clear();speakers=new WeakMap();nativeSpeakers=new WeakMap();if(characters)characters.reset(false);
        if(watchedFonts)watchedFonts.removeEventListener('loadingdone',refresh);watchedFonts=null;settling.clear();
        if(observer)observer.disconnect();observer=null;observedBody=null;walk=null;scanAgain=false;dirty.clear();installed=false;
        for(const [node,r] of nodes)if(node.nodeValue===r.shown&&r.source!==r.shown){node.nodeValue=r.source;r.shown=r.source;}
        for(const [node,records] of attributes)restoreAttributes(node,records);
        for(const element of fontLeases.keys())restoreFont(element);
        nodes.clear();attributes.clear();
        for(const h of hooks){h.active=false;if(h.owner[h.name]===h.replacement)h.owner[h.name]=h.original;}
        hooks.length=0;
        // Translation restoration must not undo a separately selected font.
        // Text remains original because text() still gates on enabled.
        if(fontIndependent()){install();refresh();pump();}
    }
    const status=()=>({enabled,epoch,engine,fieldFormats:!!fields,hooked:installed,live:nodes.size+attributes.size,applied,pending:pending.size});
    function command(q){
        if(fields)fields.configure(q,epoch);
        if(q.op==='translationEnable'||q.op==='translationPoll'){
            if(q.op==='translationPoll'&&q.menuLabels!==undefined){receiveLabels(q.menuLabels);refresh();}
            openingKeep=q.openingKeep||'';if(typeof q.openingHealthy==='boolean'){openingHealth=q.liveFill===false?null:q.openingHealthy;healthUntil=Date.now()+1200;}
        }
        if(q.op==='fontPreferences'){
            if(!customFont||!customFont.configure)throw Error('Font switching unavailable');
            if(engine==='vnmaker'&&q.mode==='custom'&&!(g.gs&&g.gs.Font&&g.gs.Font.prototype&&typeof g.gs.Font.prototype.set==='function'&&typeof g.gs.Font.prototype.toString==='function'))throw Error('Font switching unavailable');
            return customFont.configure(q).then(receipt=>Object.assign(receipt,{enabled,writebackPending:enabled||fontIndependent(),restorePending:(enabled||fontIndependent())&&q.mode==='default'}));
        }
        if(q.op==='translationPrepare'){openingHealth=null;restore();epoch++;cache=new Map();outputs.clear();pending.clear();queue=[];retry.clear();refresh();return Object.assign(status(),{characterRuntimeContract:characters?characters.prepare(q):null});}
        if(q.op==='translationEnable'){if(!q.prepared){restore();epoch++;cache.clear();outputs.clear();pending.clear();queue=[];retry.clear();}if(q.menuLabels!==undefined)receiveLabels(q.menuLabels);enabled=true;if(engine==='tyrano')resumeLivePage();install();refresh();pump();return status();}
        if(q.op==='translationDisable'){restore();epoch++;pending.clear();queue=[];return Object.assign(status(),{revealReport:{pages:pages.splice(0)}});}
        if(q.op==='translationPoll'){install();const role=characters?characters.poll(q,compatible):{};return Object.assign(status(),{revealReport:{pages:pages.splice(0)},currentMessage:opening?opening.source:currentLayer&&(characterNodes.get(currentLayer)||{}).source||'',texts:enabled?queue.splice(0,32):[],ahead:enabled?nextLines.splice(0):[],menuHits:menuHits.splice(0)},role);}
        if(q.op==='translationRetry'){if(q.epoch===epoch&&typeof q.source==='string'){pending.delete(key(q.source));retry.set(key(q.source),Date.now()+30000);if(retry.size>4096)retry.delete(retry.keys().next().value);}return {accepted:0};}
        if(q.op==='translationApply'){
            let accepted=0;const sources=[],changed=new Set();
            if((enabled||q.prime)&&q.epoch===epoch)for(const e of (Array.isArray(q.entries)?q.entries:[]).slice(0,256)){
                if(!e||!valid(e.source)||!compatible(e.source,e.text)||(cache.size>=150000&&!cache.has(key(e.source))))continue;
                if(engine==='vnmaker'&&cache.get(key(e.source))!==e.text){staticTextRevision++;changed.add(key(e.source));}
                cache.set(key(e.source),e.text);sources.push(e.source);outputs.add(key(e.text));pending.delete(key(e.source));retry.delete(key(e.source));accepted++;
            }
            queue=queue.filter(s=>!cache.has(s));
            // Read back after the entire mutation, so colliding normalized keys
            // cannot certify the earlier value that was overwritten.
            const receipt={accepted,epoch,stale:q.epoch!==epoch};
            if(typeof fusionSourcePairsHash==='function')receipt.sourcePairsHash=fusionSourcePairsHash(sources.map(source=>({source,text:cache.get(key(source))})));
            if(changed.size&&staticDraws.size)repaintStaticLabels(changed);
            if(accepted){refresh();pump();}return receipt;
        }
        if(q.op==='translationStatus')return status();throw Error('Unsupported narrative translation request');
    }
    return {acceptFields:q=>{
        if(fields)fields.configure(q,epoch);
        // A desktop connection may adopt a running startup session. The
        // wrapper then skips translationEnable to avoid clearing its cache.
        if(q.menuLabels!==undefined&&(q.epoch==null||q.epoch===epoch)){receiveLabels(q.menuLabels);refresh();pump();}
    },command,ensureInstalled:install,capture:text};
}
if(typeof module==='object'&&module.exports)module.exports=createFusionNovelTranslation;
