/* Construct 2 Text and SpriteFont paint through their own draw order and bounding quad.
   The game owns its text, collision geometry, events and original glyph atlas. */
(function (g) {
    'use strict';
    var transport=g.__fusionWebTransport;
    if(!transport)return;
    var startup=JSON.parse(transport.startup()),epoch=0,enabled=false,adopt=false,hello=false;
    var catalog=new Set(g.__fusionC2Catalog||[]),cache=new Map(),states=new Map(),seen=new Set(),queue=[];
    var sorted=null,ready=false,draws=0,wrappers=new Set();
    var families='"Segoe UI","Microsoft YaHei UI","Microsoft JhengHei UI","Yu Gothic UI","Malgun Gothic",sans-serif';
    function invalidate() {
        states.forEach(function(s,inst){if(inst.runtime)inst.runtime.redraw=true;});
    }
    function release(s){
        if(s.texture&&s.gl){try{s.gl.deleteTexture(s.texture);}catch(ignore){}}
        s.texture=null;s.gl=null;s.canvas=null;s.paintKey=null;
    }
    function reset(){
        invalidate();states.forEach(release);states.clear();queue=[];seen.clear();sorted=null;
    }
    function match(prefix){
        if(!sorted)sorted=Array.from(new Set(Array.from(catalog).concat(Array.from(cache.keys())))).sort();
        var lo=0,hi=sorted.length;
        while(lo<hi){var mid=(lo+hi)>>>1;if(sorted[mid]<prefix)lo=mid+1;else hi=mid;}
        var first=sorted[lo],next=sorted[lo+1];
        return first&&first.indexOf(prefix)===0&&!(next&&next.indexOf(prefix)===0)?first:null;
    }
    var segmenter=typeof Intl!=='undefined'&&Intl.Segmenter?new Intl.Segmenter(undefined,{granularity:'grapheme'}):null;
    var fieldNames=Object.create(null);
    var fields=[], fieldWords=Object.create(null), fieldHits=0;
    function argumentsFor(parts,slots,source,missing) {
        if(source.indexOf(parts[0])!==0)return null;
        var at=parts[0].length, args=[];
        for(var i=0;i<slots.length;i++){
            var next=parts[i+1], end=i===slots.length-1?source.length-next.length:source.indexOf(next,at);
            if(end<=at||end-at>128||source.substr(end,next.length)!==next)return null;
            var word=source.slice(at,end);
            if(!/^[-+]?\d+(?:\.\d+)?$/.test(word)){
                var translated=cache.has(word)?cache.get(word):fieldWords[word];
                if(slots[i]==='%d')return null;
                if(!translated||translated===word){if(!missing)return null;missing.push(word);}
                else word=translated;
            }
            args.push(word);at=end+next.length;
        }
        return at===source.length?args:null;
    }
    var cardinals=new Map(),categoryHits=0,categoryFallbacks=0,decoratedHits=0;
    function sameCategory(row,args){
        if(!row.Category)return true;
        if(typeof Intl==='undefined'||!Intl.PluralRules)return false;
        try{
            if(!cardinals.has(row.Locale))cardinals.set(row.Locale,new Intl.PluralRules(row.Locale));
            var rules=cardinals.get(row.Locale);
            return ':'+args.map(function(value){return rules.select(Number(value));}).join(',')===row.Category;
        }catch(unsupported){return false;}
    }
    var edges=null;
    try{edges=[new RegExp('^[\\s\\p{P}\\p{S}]+','u'),new RegExp('[\\s\\p{P}\\p{S}]+$','u')];}catch(unsupported){}
    function decoratedValue(source){
        if(!edges||source.length>6000||source.indexOf('\n')!==-1)return null;
        var numbered=/^\s*(?:\(\d+\)|\d+[.)])\s+/.exec(source),leading=numbered||edges[0].exec(source),trailing=edges[1].exec(source);
        var left=leading?Math.min(32,leading[0].length):0,right=trailing?Math.min(32,trailing[0].length):0;
        if(left&&!numbered&&/[0-9]/.test(source.charAt(left)))left=0;
        if(right&&/[0-9]/.test(source.charAt(source.length-right-1)))right=0;
        for(var trim=1;trim<=left+right;trim++){
            var found=null;
            for(var start=Math.max(0,trim-right);start<=Math.min(trim,left);start++){
                if(numbered&&start&&start!==numbered[0].length)continue;
                var end=source.length-trim+start;if(end<=start)continue;
                if(/[\[\]{}<>\\\/_#%$]/.test(source.slice(0,start)+source.slice(end)))continue;
                var core=source.slice(start,end),text=cache.has(core)?cache.get(core):fieldValue(core);
                if(text==null)continue;
                var candidate=source.slice(0,start)+text+source.slice(end);
                if(found!==null&&found!==candidate)return null;
                found=candidate;
            }
            if(found!==null){decoratedHits++;return found;}
        }
        return null;
    }
    var expressions=[];
    catalog.forEach(function(key){
        var slots=key.match(/\{value\d+\}/g);
        if(slots&&slots.length<=6)expressions.push({owner:key,slots:slots,parts:key.split(/\{value\d+\}/g)});
    });
    var shortLabel=null;
    try{shortLabel=new RegExp("^[\\p{L}\\p{M}]+(?:[ '’-][\\p{L}\\p{M}]+){1,3}$","u");}catch(ignore){}
    function labelName(source){
        if(!shortLabel || source.length>64 || source.indexOf(' ')<0 || !shortLabel.test(source))return null;
        var first=source.indexOf(' '),last=source.lastIndexOf(' '),result=null;
        var sides=[['<'+source.slice(0,first+1),source.slice(first+1)],['>'+source.slice(last),source.slice(0,last)]];
        for(var side of sides){
            var parts=fieldNames[side[0]],word=cache.get(side[1])||fieldWords[side[1]];
            if(!parts||!word)continue;
            var text=parts[0]+word+parts[1];
            if(result!==null&&result!==text)return null;
            result=text;
        }
        return result;
    }
    function fieldValue(source) {
        if(source.length>480)return null;
        var result=null, authored=false;
        for(var i=0;i<fields.length;i++){
            var row=fields[i];if(row.Owner===source||authored&&!row.Authored)continue;
            var args=argumentsFor(row.Parts,row.Slots,source);if(!args)continue;
            if(!sameCategory(row,args)){categoryFallbacks++;continue;}
            if(row.Category)categoryHits++;
            var value=row.Target.map(function(piece){return typeof piece==='number'?args[piece]:piece;}).join('');
            if(result!==null&&authored===row.Authored&&result!==value)return null;
            result=value;authored=row.Authored;
        }
        if(result!==null){fieldHits++;return result;}
        for(var k=0;k<expressions.length;k++){
            var expr=expressions[k], missing=[], values=argumentsFor(expr.parts,expr.slots,source,missing);
            if(!values)continue;
            if(missing.length){
                if(!seen.has(source)&&queue.length<256){seen.add(source);queue.push(source);}
                continue;
            }
            if(cache.has(expr.owner)){
                var format=cache.get(expr.owner), tokens=format.match(/\{value\d+\}/g)||[];
                if(tokens.length===expr.slots.length&&expr.slots.every(function(t){return tokens.filter(function(v){return v===t;}).length===1;})){
                    fieldHits++;return format.replace(/\{value\d+\}/g,function(t){return values[expr.slots.indexOf(t)];});
                }
            }
            if(!seen.has(expr.owner)&&queue.length<256){seen.add(expr.owner);queue.push(expr.owner);}
        }
        return null;
    }
    function view(s,source){
        if(!source){s.owner=s.target=s.last=null;return source;}
        if(catalog.has(source)){
            s.last=source;s.owner=s.target=null;
            if(cache.has(source))return cache.get(source);
            if(!seen.has(source)&&queue.length<256){seen.add(source);queue.push(source);}
            return source;
        }
        if(!s.last||source.indexOf(s.last)!==0||!s.owner||s.owner.indexOf(source)!==0){s.owner=null;s.target=null;}
        s.last=source;
        var owner=s.owner||match(source);
        if(!owner){
            var number=/^\s*(?:\(\d+\)|\d+[.)])\s+/.exec(source);
            if(number&&number[0].length<source.length){
                var base=match(source.slice(number[0].length));
                if(base&&cache.has(base)){s.owner=owner=number[0]+base;s.target=number[0]+cache.get(base);}
            }
        }
        if(!owner||owner===source){
            if(cache.has(source))return cache.get(source);
            var field=fieldValue(source);if(field===null)field=labelName(source);if(field===null)field=decoratedValue(source);if(field!==null)return field;
        }
        if(!owner)return source;
        if(!s.target&&cache.has(owner)){s.owner=owner;s.target=cache.get(owner);}
        if(s.target){
            if(owner===source||!segmenter)return s.target;
            var glyphs=Array.from(segmenter.segment(s.target));
            var number=/^\s*(?:\(\d+\)|\d+[.)])\s+/.exec(owner), offset=number&&s.target.indexOf(number[0])===0?number[0].length:0;
            var count=offset+Math.max(1,Math.ceil((glyphs.length-offset)*(source.length-offset)/Math.max(1,owner.length-offset)));
            return glyphs.slice(0,count).map(function(x){return x.segment;}).join('');
        }
        if(source===owner&&catalog.has(source)&&!seen.has(source)&&queue.length<256){seen.add(source);queue.push(source);}
        return source;
    }
    var spriteStyles=new WeakMap();
    function spriteStyle(inst){
        var img=inst.texture_img||(inst.type&&inst.type.texture_img);
        var cw=Math.floor(inst.characterWidth),ch=Math.floor(inst.characterHeight);
        if(!img||!img.width||!img.height||!(cw>0&&ch>0))return null;
        var signature=[img.currentSrc||img.src,img.width,img.height,cw,ch].join('|'),saved=spriteStyles.get(img);
        if(saved&&saved.key===signature)return saved.style;
        var style=null;
        try{
            var w=Math.min(img.width,Math.floor(512/cw)*cw),h=Math.min(img.height,Math.floor(512/ch)*ch);
            if(w<cw||h<ch)return null;
            var tile=g.document.createElement('canvas');tile.width=w;tile.height=h;
            var context=tile.getContext('2d');context.drawImage(img,0,0,w,h,0,0,w,h);
            var px=context.getImageData(0,0,w,h).data,inside=new Map(),outside=new Map(),heights=[];
            function opaque(x,y){return px[(y*w+x)*4+3]>=170;}
            function top(hist){var best=null,count=0;hist.forEach(function(v,k){if(v>count){best=k;count=v;}});return best;}
            function color(k){return 'rgb('+[(k>>16)&255,(k>>8)&255,k&255].join(',')+')';}
            for(var y0=0;y0+ch<=h;y0+=ch)for(var x0=0;x0+cw<=w;x0+=cw){
                var lo=ch,hi=-1;
                for(var y=0;y<ch;y++)for(var x=0;x<cw;x++){
                    var xx=x0+x,yy=y0+y;if(!opaque(xx,yy))continue;
                    lo=Math.min(lo,y);hi=Math.max(hi,y);
                    var i=(yy*w+xx)*4,k=(px[i]<<16)|(px[i+1]<<8)|px[i+2];
                    var edge=!x||!y||x+1===cw||y+1===ch||!opaque(xx-1,yy)||!opaque(xx+1,yy)||!opaque(xx,yy-1)||!opaque(xx,yy+1);
                    var hist=edge?outside:inside;hist.set(k,(hist.get(k)||0)+1);
                }
                if(hi>=lo)heights.push(hi-lo+1);
            }
            var fill=top(inside),border=top(outside);if(fill===null)fill=border;
            if(fill!==null&&heights.length){
                heights.sort(function(a,b){return a-b;});
                var outline=border!==null&&fill!==border&&outside.get(border)>2*(inside.get(border)||0);
                style={color:color(fill),outline:outline?color(border):'',height:heights[Math.floor(heights.length/2)]};
            }
        }catch(unreadable){}
        spriteStyles.set(img,{key:signature,style:style});return style;
    }
    function bitmap(inst,s,shown,sprite){
        var w=Math.ceil(inst.width),h=Math.ceil(inst.height);
        if(!(w>0&&h>0&&w<=4096&&h<=4096&&w*h<=4194304))return null;
        var size=sprite?Number(inst.characterHeight)*Number(inst.characterScale):Number(inst.pxHeight)||Number(inst.ptSize)*4/3;
        size=Math.max(1,Math.min(h,size||16));
        var atlas=sprite?spriteStyle(inst):null;
        if(atlas)size=Math.max(1,Math.min(h,atlas.height*(Number(inst.characterScale)||1)));
        var font=sprite?'':String(inst.font||'').trim(),color=atlas?atlas.color:sprite?'#fff':inst.color||'#fff';
        var align=Number(inst.halign)||0,vertical=Number(inst.valign)||0;
        if(!sprite){align/=2;vertical/=2;}
        var key=JSON.stringify([shown,w,h,size,font,color,align,vertical,atlas&&atlas.outline]);
        if(s.paintKey===key)return s.canvas;
        release(s);
        var canvas=g.document.createElement('canvas');canvas.width=w;canvas.height=h;
        var ctx=canvas.getContext('2d');if(!ctx)return null;
        var style=/(?:^|\s)(bold|italic)(?:\s|$)/i.test(font)?font.match(/(?:bold|italic)/gi).join(' ')+' ':'';
        var face=font.replace(/^.*?\d+(?:\.\d+)?(?:pt|px)\s+/i,'');
        if(!face||face===font)face='';else face+=',';
        var lines=[];
        function layout(){
            ctx.font=style+size+'px '+face+families;lines=[];
            shown.split(/\r?\n/).forEach(function(row){
                var line='';Array.from(row).forEach(function(ch){
                    if(line&&ctx.measureText(line+ch).width>w){lines.push(line);line='';}line+=ch;
                });lines.push(line);
            });
        }
        layout();if(lines.length*size*1.2>h){size=Math.max(1,Math.floor(h/(lines.length*1.2)));layout();}
        ctx.textBaseline='top';ctx.fillStyle=color;
        var top=Math.max(0,(h-lines.length*size*1.2)*vertical);
        lines.forEach(function(line,i){var x=Math.max(0,(w-ctx.measureText(line).width)*align),y=top+i*size*1.2;
            if(atlas&&atlas.outline){ctx.strokeStyle=atlas.outline;ctx.lineWidth=Math.max(1,Number(inst.characterScale)||1)*2;ctx.lineJoin='round';ctx.strokeText(line,x,y,w);}
            ctx.fillText(line,x,y,w);});
        s.canvas=canvas;s.paintKey=key;return canvas;
    }
    function paint(inst,s,shown,sprite,renderer,gl){
        inst.update_bbox();var q=inst.bquad;
        if(!q||!renderer)return false;
        var canvas=bitmap(inst,s,shown,sprite);if(!canvas)return false;
        if(gl){
            if(typeof renderer.loadTexture!=='function'||typeof renderer.quad!=='function')return false;
            if(!s.texture||s.gl!==renderer){s.gl=renderer;s.texture=renderer.loadTexture(canvas,false,inst.runtime.linearSampling);}
            if(!s.texture)return false;
            renderer.setTexture(s.texture);renderer.setOpacity(inst.opacity);
            renderer.quad(q.tlx,q.tly,q.trx,q.try_,q.brx,q.bry,q.blx,q.bly);
        }else{
            renderer.save();
            try{renderer.globalAlpha=inst.opacity;renderer.translate(q.tlx,q.tly);renderer.rotate(inst.angle||0);renderer.drawImage(canvas,0,0,inst.width,inst.height);}
            finally{renderer.restore();}
        }
        draws++;return true;
    }
    function install(){
        var plugins=g.cr&&g.cr.plugins_;if(!plugins)return;
        ['Text','Spritefont2'].forEach(function(name){
            var proto=plugins[name]&&plugins[name].prototype.Instance&&plugins[name].prototype.Instance.prototype;
            if(!proto||wrappers.has(proto))return;
            var any=false;
            ['draw','drawGL'].forEach(function(method){
                var draw=proto[method];if(typeof draw!=='function')return;any=true;
                proto[method]=function(renderer){
                    if(enabled&&typeof this.text==='string'&&this.text.length<=6000){
                        var s=states.get(this);
                        if(!s&&states.size<8192){s={};states.set(this,s);}
                        if(s){var shown=view(s,this.text);
                            if(shown!==this.text)try{if(paint(this,s,shown,name==='Spritefont2',renderer,method==='drawGL'))return;}catch(ignore){}
                        }
                    }
                    return draw.apply(this,arguments);
                };
            });
            if(any){
                var destroy=proto.onDestroy;
                proto.onDestroy=function(){var s=states.get(this);if(s){release(s);states.delete(this);}if(destroy)return destroy.apply(this,arguments);};
                wrappers.add(proto);ready=true;
            }
        });
    }
    function status(){return {epoch:epoch,enabled:enabled,hooked:ready,applied:draws,fieldFormats:true,fieldHits:fieldHits};}
    function command(q){
        if(Array.isArray(q.fieldFormats)&&(q.op==='translationEnable'||q.op==='translationPoll')&&(q.epoch===undefined||q.epoch===epoch))
        {
            fields=q.fieldFormats.slice(0,2048);
            fieldWords=Object.assign(Object.create(null),q.fieldWords||{});
            fieldNames=Object.assign(Object.create(null),q.fieldNames||{});
        }
        switch(q.op){
        case 'translationPrepare':
            fields=[];fieldNames=Object.create(null);fieldWords=Object.create(null);fieldHits=0;categoryHits=0;categoryFallbacks=0;decoratedHits=0;
            if(adopt&&q.preserveStartup&&enabled){adopt=false;return status();}
            adopt=false;enabled=false;epoch++;reset();cache.clear();return status();
        case 'translationEnable': enabled=true;install();invalidate();return status();
        case 'translationDisable': enabled=false;adopt=false;epoch++;reset();return status();
        case 'translationStatus': return status();
        case 'translationPoll': return {epoch:epoch,fieldHits:fieldHits,categoryHits:categoryHits,categoryFallbacks:categoryFallbacks,decoratedHits:decoratedHits,texts:enabled?queue.splice(0,128):[],ahead:[]};
        case 'translationRetry': if(q.epoch===epoch)seen.delete(q.source);return status();
        case 'translationApply':
            if(q.epoch!==epoch||!enabled&&!q.prime)return {epoch:epoch,stale:true,reason:'inactiveEpoch',applied:0};
            var accepted=[];
            (Array.isArray(q.entries)?q.entries:[]).slice(0,256).forEach(function(row){
                if(!row||typeof row.source!=='string'||!row.source||row.source.length>6000||typeof row.text!=='string'||!row.text.trim()||row.text.length>12000||row.source.indexOf('\0')>=0||row.text.indexOf('\0')>=0||row.text.indexOf('⟦RPG')>=0||cache.size>=150000&&!cache.has(row.source))return;
                if(!cache.has(row.source))sorted=null;
                cache.set(row.source,row.text);seen.delete(row.source);accepted.push(row);
            });
            queue=queue.filter(function(source){return !cache.has(source);});invalidate();
            return {epoch:epoch,applied:accepted.length,sourcePairsHash:fusionSourcePairsHash(accepted)};
        default: throw Error('Unsupported Construct 2 operation');
        }
    }
    if(startup.enabled){
        Object.keys(startup.entries||{}).slice(0,150000).forEach(function(key){if(typeof startup.entries[key]==='string')cache.set(key,startup.entries[key]);});
        enabled=true;adopt=true;
    }
    function tick(){
        install();if(!hello){transport.hello();hello=true;}
        var raw=transport.request();if(!raw)return;
        var q=JSON.parse(raw),reply;
        try{reply={id:q.id,ok:true,result:command(q)};}catch(e){reply={id:q.id,ok:false,error:String(e.message||e).slice(0,100)};}
        if(q.id<0){clearInterval(timer);return;}if(!q.restoreIntent)transport.reply(JSON.stringify(reply));
    }
    g.__fusionWebInstall=install;
    if(g.document)g.document.addEventListener('load',install,true);
    var timer=setInterval(tick,50);tick();
}(window));
