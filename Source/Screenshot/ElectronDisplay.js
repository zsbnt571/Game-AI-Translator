// Runs in an isolated renderer world. No Node API, markup or game-specific selectors.
(() => {
    const records = new Map(), values = new Map(), pending = new Set(), retry = new Map();
    // Cache hits are observations, never work for the translator.
    const seenDisplay=new Set(), painted=new Set();
    function observeDisplay(key,parent) {
        if (seenDisplay.size>=50000 || seenDisplay.has(key) || !parent?.isConnected || !parent.getClientRects().length) return;
        seenDisplay.add(key);painted.add(key);
    }
    let enabled = false, epoch = 0, applied = 0, seen = Date.now(), scheduled = false;
    const skip = 'script,style,noscript,template,textarea,input,select,option,code,pre,[contenteditable]:not([contenteditable="false"]),[aria-hidden="true"],[role="textbox"]';
    // HTML source indentation collapses inside a text node. A <br> or a block
    // already separates nodes. Keep the raw span for repaint and exact undo.
    const htmlKey = s => s.trim().replace(/[ \t\r\n\f]+/g,' ');
    // Attr nodes have their own identity, even when the same element also has
    // children. Never inspect a form value, HTML source or event attributes.
    const labels = ['placeholder','title','alt'];
    // Only the display surface should enqueue translation. ARIA labels
    // are accessibility metadata, not hover text (the latter uses title).
    const fields = typeof createFusionFieldFormats==='function' ? createFusionFieldFormats(k=>values.get(k)) : null;
    const domain = /^(?:[\p{L}\d-]+\.)+[a-z]{2,24}(?::\d+)?(?:[/?#]\S*)?$/iu;
    const owner = n => n.nodeType===2 ? n.ownerElement : n.parentElement;
    const read = n => n.nodeType===2 ? n.value : n.data;
    function write(n,value) { if(n.nodeType===2)n.value=value;else n.data=value; }
    function inspect(node) {
        if (!enabled) return;
        if (node.nodeType===1) {
            for (const name of labels) {
                const attr=node.getAttributeNode(name);
                if (attr) inspect(attr);
            }
            return;
        }
        if (node.nodeType!==3 && node.nodeType!==2) return;
        const old = records.get(node);
        if (old && read(node) === old.paint) { observeDisplay(old.key,owner(node)); return; }
        records.delete(node);
        const parent = owner(node);
        if (!parent?.isConnected || parent.closest(node.nodeType===2
            ? 'script,style,noscript,template,code,pre,[contenteditable]:not([contenteditable="false"]),[aria-hidden="true"],input[type="password"]'
            : skip)) return;
        const original = read(node), body = original.trim(), key = htmlKey(body);
        if (!key || key.length > 6000 || !/\p{L}/u.test(key) || /^(?:https?|file|data|blob):/i.test(key)) return;
        if (domain.test(key)) return;
        const value = values.get(key) || fields?.render(key);
        if (!value) {
            if (node.nodeType===2 && node.name==='alt' && (!parent.complete || parent.naturalWidth)) return;
            if (pending.size < 2048 && !(retry.get(key) > Date.now()) && parent.getClientRects().length)
                pending.add(key);
            return;
        }
        if (records.size >= 16000) return;
        if (key === value) { observeDisplay(key,parent); return; }
        const i = original.indexOf(body);
        const paint = original.slice(0,i) + value + original.slice(i + body.length);
        records.set(node,{original,paint,key});
        write(node,paint);
        observeDisplay(key,parent);
        applied++;
    }
    function walk(root) {
        if (!root || !enabled) return;
        if (root.nodeType === 3) { inspect(root); return; }
        if (root.nodeType===1) inspect(root);
        const iter = document.createTreeWalker(root,NodeFilter.SHOW_TEXT|NodeFilter.SHOW_ELEMENT);
        for (let i=0,n; i<20000 && (n=iter.nextNode()); ++i) inspect(n);
    }
    function clean(all) {
        for (const [node,rec] of records) {
            if (!all && owner(node)?.isConnected) continue;
            if (read(node) === rec.paint) write(node,rec.original);
            records.delete(node);
        }
    }
    const observer = new MutationObserver(list => {
        if (!enabled) return;
        for (const change of list) {
            if (change.type === 'characterData') inspect(change.target);
            else if (change.type === 'attributes' && labels.includes(change.attributeName)) inspect(change.target);
            else if (change.type === 'attributes') walk(change.target);
            else for (const child of change.addedNodes) walk(child);
        }
        clean(false);
    });
    function deactivate() {
        observer.disconnect(); enabled=false; pending.clear(); retry.clear(); painted.clear(); seenDisplay.clear(); clean(true);
    }
    function refresh() {
        if (!enabled || scheduled) return;
        scheduled=true;
        requestAnimationFrame(()=>{scheduled=false;walk(document.body);});
    }
    function state() { return {enabled,epoch,live:records.size,applied,hooked:true,fieldFormats:!!fields}; }
    // Restore owned text if Fusion exits without a disable request.
    const lease=setInterval(()=>{if (Date.now()-seen>60000 && enabled) deactivate();},3000);
    return function(q) {
        seen=Date.now();
        fields?.configure(q,epoch);
        switch(q.op) {
        case 'translationPrepare':
            deactivate();epoch++;values.clear();applied=0;return state();
        case 'translationEnable':
            if (!q.prepared) {deactivate();epoch++;values.clear();}
            enabled=true;
            observer.observe(document,{subtree:true,childList:true,characterData:true,attributes:true,attributeFilter:['hidden','class','aria-hidden',...labels]});
            walk(document.body);return state();
        case 'translationDispose': clearInterval(lease);
        case 'translationDisable': deactivate();epoch++;return state();
        case 'translationPoll': {
            if (fields && Array.isArray(q.fieldFormats) && (q.epoch==null||q.epoch===epoch)) refresh();
            const texts=[];
            for(const s of pending) {
                pending.delete(s);
                if (!values.has(s)&&!fields?.render(s)&&!(retry.get(s)>seen)) {texts.push(s);retry.set(s,seen+30000);}
                if(texts.length===8) break;
            }
            if(retry.size>4096) retry.clear();
            const observedDisplay=[];
            let units=0;
            for(const source of painted) {
                if (observedDisplay.length>=128 || units+source.length>48000) break;
                painted.delete(source);observedDisplay.push(source);units+=source.length;
            }
            return {...state(),texts,observedDisplay};
        }
        case 'translationRetry':
            if(q.epoch===epoch) {retry.delete(htmlKey(q.source));refresh();}
            return {accepted:true};
        case 'translationApply': {
            let accepted=0;
            if ((enabled||q.prime) && q.epoch===epoch) {
                for(const e of (q.entries||[]).slice(0,256)) {
                    if(!e||typeof e.source!=='string'||typeof e.text!=='string'||!e.source.trim()||
                        !e.text.trim()||e.source.length>6000||e.text.length>12000||e.text.includes('\0')||
                        (values.size>=150000&&!values.has(e.source))) continue;
                    const key=htmlKey(e.source);
                    if(values.has(key)&&values.get(key)!==e.text) {
                        for(const [node,rec] of records) if(rec.key===key) {
                            if(read(node)===rec.paint)write(node,rec.original);
                            records.delete(node);
                        }
                    }
                    values.set(key,e.text);pending.delete(key);retry.delete(key);accepted++;
                }
                if(accepted)refresh();
            }
            return {accepted,epoch,stale:epoch!==q.epoch};
        }
        case 'translationStatus': return state();
        default: throw Error('Unknown translation command');
        }
    };
})()
