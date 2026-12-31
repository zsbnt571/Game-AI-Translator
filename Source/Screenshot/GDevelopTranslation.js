/* GDevelop's game logic and text behaviors read _str. Change only the
   renderer-owned Pixi text. Old replies must not replace newer game state. */
function createFusionGDevelopRenderer(g,enabled,translate,changed,cached){
    'use strict';
    const live=new Map();
    let installed=false,frame=0;
    function drawable(r){
        return r&&r._object&&typeof r._object._str==='string'&&r._text&&
            !r._text.destroyed&&!r._text._destroyed&&typeof r._text.text==='string';
    }
    function restore(r,item){
        if(!item||item.value===null||!drawable(r))return;
        if(r._text.text===item.value)r._text.text=r._object._str||' ';
        item.value=null;
    }
    function paint(r){
        try{
            if(!drawable(r)){live.delete(r);return;}
            const o=r._object,t=r._text,s=o._str;
            let item=live.get(r);
            if(!item){
                if(live.size>=2048)return;
                item={source:s,value:null,since:cached?Date.now()+130:0,last:Date.now()};
                live.set(r,item);
            }
            // Ignore a third-party override. Only replace our previous output
            // or the exact string most recently supplied by the game.
            if(t.text!==(s||' ')&&t.text!==s&&t.text!==item.value){item.value=null;return;}
            if(!enabled()||!s||s.length>6000){restore(r,item);return;}
            if(s!==item.source){
                const now=Date.now();
                const growing=s.startsWith(item.source)&&item.source.length>0&&now-item.last<180;
                restore(r,item);item.source=s;item.last=now;item.since=growing?now+165:(cached?now+100:0);
            }
            if(item.since&&Date.now()<item.since&&!(cached&&cached(s)))return;
            if(t.visible===false||t.worldVisible===false||t.renderable===false||typeof o.isHidden==='function'&&o.isHidden())return;
            // Do not queue interpolated numeric counters or paths.
            if(/^(?:[^\d\r\n]{0,18}[:：]\s*)?[-+]?\d+(?:[.,:/]\d+)*\s*%?$/.test(s.trim())||
                /^(?:https?:\/\/|(?:res|asset):\/\/)|\.(?:png|ogg|wav|jpg|webp)$/i.test(s.trim()))return;
            const result=translate(s);
            if(typeof result!=='string'||!result||result===s){restore(r,item);return;}
            if(t.text!==result){t.text=result;changed();}
            item.value=result;
        }catch(_){/* A missing renderer must never interrupt the game loop. */}
    }
    function install(){
        if(installed)return true;
        const P=g.gdjs&&g.gdjs.TextRuntimeObjectRenderer&&g.gdjs.TextRuntimeObjectRenderer.prototype;
        if(!P||typeof P.updateString!=='function'||typeof P.updateStyle!=='function'||typeof P.destroy!=='function')return false;
        for(const name of ['updateString','updateStyle','ensureUpToDate','updatePosition']){
            const original=P[name];if(typeof original!=='function')continue;
            P[name]=function(){
                const value=original.apply(this,arguments);
                if(name==='updateString'||name==='updateStyle'||!live.has(this))paint(this);
                return value;
            };
        }
        const destroy=P.destroy;
        P.destroy=function(){live.delete(this);return destroy.apply(this,arguments);};
        installed=true;return true;
    }
    function refresh(){for(const r of live.keys())paint(r);}
    function tick(){if(enabled()&&++frame%3===0)refresh();}
    return {install,refresh,tick,count:()=>live.size};
}
