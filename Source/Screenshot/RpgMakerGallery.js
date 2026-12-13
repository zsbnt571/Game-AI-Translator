/* Shared by loose and packaged RPG Maker MV/MZ games. */
function createFusionRpgGallery(g) {
    "use strict";
    var hooks=[];
    function wrap(object,key,replacement){if(!object||typeof object[key]!=="function")return;var old=object[key],next=replacement(old);object[key]=next;hooks.push({object:object,key:key,old:old,next:next});}
    function current(){return g.$gameMap&&g.$gameMap.mapId()||0;}
    var galleryOpen=false;
    // A replay room uses normal map events. Only the player's interaction page
    // and the choices in that exact command list may see the extra access.
    var roomData=null, roomEvents=null, roomId=0, roomIndex=null;
    function roomName(name){
        return /(?:回想(?:部屋|ルーム|屋|室|房|厅)|回忆(?:屋|房|室)|回憶(?:屋|房|室)|画廊|畫廊|ギャラリー|(?:^|[\s_♡♥-])(?:gallery|(?:replay|recollection|memory|memories)\s*(?:room|hall))(?:$|[\s_\d-])|^[♡♥\s]*(?:memories|回想)[♡♥\s\d]*$)/i.test(String(name||""));
    }
    function showsMedia(command){
        var p=command.parameters||[];
        return command.code===231||command.code===261||
            (command.code===356&&/^(?:showpicture|showmovie)\s/i.test(String(p[0])))||
            (command.code===357&&/^(?:showpicture|showmovie)$/i.test(String(p[1])));
    }
    function replayText(command){
        return (command.code===401||command.code===102)&&/回想|思い出しま|重[溫温]|\b(?:replay|relive|recollect|view (?:the |this )?scene)\b/i.test(String(command.parameters));
    }
    function replayAction(list,selectors){
        if(!list.some(function(cmd){return cmd.code===102;}))return false;
        return list.some(showsMedia)||list.some(function(cmd){
            var p=cmd.parameters||[];
            return cmd.code===122&&p[0]===p[1]&&selectors[p[0]]&&p[2]===0&&p[3]===0&&p[4]>0;
        })||(list.some(replayText)&&list.some(function(cmd){return cmd.code===117||cmd.code===201;}));
    }
    function lockedMessage(list){
        // A refusal branch must contain an explicit locked message and no gameplay actions.
        return list.every(function(cmd){return [0,101,401,115,250].indexOf(cmd.code)>=0;})&&list.some(function(cmd){
            return cmd.code===401&&/未[開开解]放|[尚还還]未解[锁鎖]|未解[锁鎖]|未解禁|未開放|未解放|未回収|未閲覧|未解錠|\b(?:locked|not (?:yet )?unlocked)\b/i.test(String(cmd.parameters));
        });
    }
    function replayBranches(list,selectors){
        var branches={};
        list.forEach(function(cmd,index){
            var p=cmd.parameters||[];
            if(cmd.code!==111||!(p[0]===0||(p[0]===1&&p[2]===0)))return;
            var alternate=-1,end=index+1;
            for(;end<list.length;end++){
                var next=list[end];
                if(next.indent<cmd.indent)break;
                if(next.indent!==cmd.indent)continue;
                if(next.code===411&&alternate===-1){alternate=end;continue;}
                if(next.code===412)break;
                return;
            }
            if(alternate<0||end>=list.length||list[end].code!==412||list[end].indent!==cmd.indent)return;
            var yes=list.slice(index+1,alternate),no=list.slice(alternate+1,end);
            if(lockedMessage(no)&&replayAction(yes,selectors))branches[index]=true;
            else if(lockedMessage(yes)&&replayAction(no,selectors))branches[index]=false;
        });
        return branches;
    }
    function replayEvent(event){
        var pages=event.pages||[],selectors={},eligible=[],strong=false;
        pages.forEach(function(page){
            var c=page.conditions||{};
            if((page.trigger===3||page.trigger===4)&&c.variableValid&&(page.list||[]).some(showsMedia))selectors[c.variableId]=true;
        });
        pages.forEach(function(page){
            var c=page.conditions||{},list=page.list||[];
            if(page.trigger!==0||c.selfSwitchValid||c.actorValid||c.itemValid||!replayAction(list,selectors))return;
            var gated=!!(c.switch1Valid||c.switch2Valid||c.variableValid),branches=replayBranches(list,selectors);
            if(!gated&&!Object.keys(branches).length)return;
            var switches={};
            if(c.switch1Valid)switches[c.switch1Id]=true;
            if(c.switch2Valid)switches[c.switch2Id]=true;
            eligible.push({page:page,gated:gated,switches:switches,branches:branches});
            var names=(g.$dataSystem&&g.$dataSystem.switches)||[];
            strong=strong||list.some(replayText)||Object.keys(switches).some(function(id){return /回想|replay|recollection/i.test(names[id]||"");});
        });
        return eligible.length?{pages:eligible,strong:strong}:null;
    }
    function activeRoom(){
        var data=g.$dataMap, id=current(), events=data&&data.events;
        if(data===roomData&&id===roomId&&events===roomEvents)return roomIndex;
        roomData=data;roomId=id;roomEvents=events;roomIndex=null;
        if(!id||!Array.isArray(events))return null;
        var info=(g.$dataMapInfos||[])[id], named=roomName(info&&info.name)||roomName(data.displayName);
        var index={}, strongCount=0, count=0;
        events.forEach(function(event){
            if(!event)return;
            var entry=replayEvent(event);
            if(entry&&(named||entry.strong)){index[event.id]=entry;count++;if(entry.strong)strongCount++;}
        });
        if(count&&(named||strongCount>=2))roomIndex=index;
        return roomIndex;
    }
    function installRoomAccess(){
        wrap(g.Game_Event&&g.Game_Event.prototype,"meetsConditions",function(original){
            return function(page){
                if(!galleryOpen||this._mapId!==current())return original.apply(this,arguments);
                var room=activeRoom(), entry=room&&room[this._eventId];
                if(!entry||!entry.pages.some(function(record){return record.gated&&record.page===page;}))return original.apply(this,arguments);
                // Retain plugin conditions and every unrelated condition on the page.
                var view=Object.create(page), conditions=Object.create(page.conditions);
                conditions.switch1Valid=false;conditions.switch2Valid=false;conditions.variableValid=false;
                view.conditions=conditions;
                return original.call(this,view);
            };
        });
        wrap(g.Game_Interpreter&&g.Game_Interpreter.prototype,"command111",function(original){
            return function(){
                var p=arguments[0]||this._params;
                if(galleryOpen&&p&&this._mapId===current()){
                    var room=activeRoom(),entry=room&&room[this._eventId],list=this._list,index=this._index;
                    var record=entry&&entry.pages.filter(function(r){return r.page.list===list;})[0];
                    if(record){
                        var value=record.branches[index];
                        if(value===undefined&&p[0]===0&&record.switches[p[1]])value=p[2]===0;
                        if(value!==undefined){
                            this._branch[this._indent]=value;
                            if(!value)this.skipBranch();
                            return true;
                        }
                    }
                }
                return original.apply(this,arguments);
            };
        });
    }
    function registeredSwitches(entry) {
        if (!entry || !Array.isArray(entry.pictures) || !entry.pictures.length) return [];
        var ids = Array.isArray(entry.switch_id) ? entry.switch_id : [entry.switch_id];
        return ids.length && ids.every(function(id) {
            return typeof id === "number" && id > 0 && id <= 2147483647 && Math.floor(id) === id;
        }) ? ids : [];
    }
    function registration() {
        var prototype = g.Window_RecList && g.Window_RecList.prototype;
        if (!prototype || typeof prototype.is_valid_picture !== "function") return null;
        var mv = g.rngd_recollection_mode_settings;
        if (mv && mv.rec_cg_set && typeof prototype.get_global_variables === "function")
            return { entries: mv.rec_cg_set, prototype: prototype, mz: false };

        // MZ declares these as top-level consts, which are not properties of window.
        var settings = g.rngdRecollectionModeMZSettings;
        var contents = g.rngdRecollectionGlobalContents;
        if (typeof window !== "undefined" && g === window) {
            if (!settings && typeof rngdRecollectionModeMZSettings !== "undefined") settings = rngdRecollectionModeMZSettings;
            if (!contents && typeof rngdRecollectionGlobalContents !== "undefined") contents = rngdRecollectionGlobalContents;
        }
        if (!settings || !contents || !contents.switches || typeof prototype.getGlobalSwitches !== "function") return null;
        var entries = g[settings.recoCgSettingList];
        return Array.isArray(entries) ? { entries: entries, contents: contents, prototype: prototype, mz: true } : null;
    }
    function supported() {
        if (galleryOpen || activeRoom()) return true;
        var registry = registration();
        return !!registry && Object.keys(registry.entries).some(function(key) { return registeredSwitches(registry.entries[key]).length > 0; });
    }
    function installRegistration() {
        var registry = registration();
        if (!registry || hooks.some(function(hook) { return hook.object === registry.prototype; })) return;
        if (!registry.mz) {
            wrap(registry.prototype, "get_global_variables", function(original) {
                return function() {
                    var result = original.apply(this, arguments);
                    var globals = this._global_variables, active = registration();
                    if (galleryOpen && globals && globals.switches && active) {
                        var copy = Object.assign({}, globals.switches);
                        Object.keys(active.entries).forEach(function(key) {
                            registeredSwitches(active.entries[key]).forEach(function(id) { copy[id] = true; });
                        });
                        globals.switches = copy;
                    }
                    return result;
                };
            });
            return;
        }
        // Scope the view to the registered row while the game draws or checks it.
        // Other author-defined conditions still run. No save data is written.
        ["drawItem", "is_valid_picture"].forEach(function(method) {
            wrap(registry.prototype, method, function(original) {
                return function(index) {
                    var active = galleryOpen && registration();
                    var ids = active && registeredSwitches(active.entries[index]);
                    if (!ids || !ids.length) return original.apply(this, arguments);
                    var source = active.contents.switches;
                    var view = Object.create(source);
                    ids.forEach(function(id) { view[id] = true; });
                    active.contents.switches = view;
                    try { return original.apply(this, arguments); }
                    finally { active.contents.switches = source; }
                };
            });
        });
    }
    function refresh() {
        if (g.$gameMap && g.$gameMap.requestRefresh) g.$gameMap.requestRefresh();
        var scene = g.SceneManager && g.SceneManager._scene, list = scene && scene._rec_list;
        if (list && g.Window_RecList && list instanceof g.Window_RecList) {
            if (typeof list.get_global_variables === "function") list.get_global_variables();
            if (typeof list.refresh === "function") list.refresh();
        }
    }
    function reset() {
        var wasOpen = galleryOpen;
        galleryOpen = false;
        hooks.forEach(function(hook) { if (hook.object[hook.key] === hook.next) hook.object[hook.key] = hook.old; });
        hooks = [];
        roomData = roomEvents = roomIndex = null; roomId = 0;
        if (wasOpen) refresh();
    }
    function setEnabled(value) {
        if (typeof value !== "boolean") throw Error("画廊开关值无效。");
        if (!value) { reset(); return true; }
        if (!supported()) return false;
        if (!galleryOpen) installRoomAccess();
        try { installRegistration(); galleryOpen = true; refresh(); }
        catch (error) { reset(); throw error; }
        return true;
    }
    function command(request) {
        if (request.op === "gallerySet" && !setEnabled(request.value)) return {supported:false, enabled:false};
        return {supported:supported(), enabled:galleryOpen};
    }
    return {supported:supported, enabled:function() { return galleryOpen; }, setEnabled:setEnabled, reset:reset, command:command};
}
if (typeof window === "undefined" && typeof module !== "undefined") module.exports = createFusionRpgGallery;
