# Fusion RGSS bridge. ASCII source, Ruby 1.8/1.9/3.x compatible.
# Only display calls are translated. Database objects, variables and save data
# retain their original values. No eval or Marshal is used for IPC.
if ENV['FUSION_RGSS_SESSION'] && ENV['FUSION_RGSS_SECRET'] && !defined?(FusionRgss157)
module FusionRgss157
  class Json
    def self.dump(v)
      case v
      when String
        '"' + v.gsub(/["\\\x00-\x1f]/) { |c| b=c.unpack('C')[0]; b==34 ? '\\"' : b==92 ? '\\\\' : sprintf('\\u%04x',b) } + '"'
      when Array then '[' + v.collect { |x| dump(x) }.join(',') + ']'
      when Hash then '{' + v.collect { |k,x| dump(k.to_s)+':'+dump(x) }.join(',') + '}'
      when TrueClass then 'true'
      when FalseClass then 'false'
      when NilClass then 'null'
      when Integer then v.to_s
      else raise 'unsupported JSON value'
      end
    end
    def initialize(s); @s=s; @i=0; @nodes=0; end
    def byte; x=@s[@i,1]; x && x.unpack('C')[0]; end
    def ws; @i+=1 while byte && [9,10,13,32].include?(byte); end
    def parse
      v=value(0); ws; raise 'JSON trailing data' if @i!=@s.size; v
    end
    def string
      raise 'JSON string expected' if byte!=34; @i+=1; s=''
      while byte
        b=byte; @i+=1; return s.respond_to?(:force_encoding) ? s.force_encoding('UTF-8') : s if b==34
        raise 'JSON control byte' if b<32
        if b==92
          b=byte; @i+=1
          if b==117
            hex=@s[@i,4]; raise 'JSON escape' unless hex && hex =~ /\A[0-9a-fA-F]{4}\z/; @i+=4; n=hex.to_i(16)
            if n>=0xd800 && n<=0xdbff
              raise 'JSON surrogate' unless @s[@i,2]=='\\u'; @i+=2; hex=@s[@i,4]; raise 'JSON surrogate' unless hex && hex =~ /\A[0-9a-fA-F]{4}\z/; @i+=4; low=hex.to_i(16)
              raise 'JSON surrogate' unless low>=0xdc00 && low<=0xdfff; n=0x10000+(n-0xd800)*1024+low-0xdc00
            elsif n>=0xdc00 && n<=0xdfff then raise 'JSON surrogate'
            end
            s << [n].pack('U')
          else
            c={34=>'"',92=>'\\',47=>'/',98=>"\b",102=>"\f",110=>"\n",114=>"\r",116=>"\t"}[b]; raise 'JSON escape' unless c; s << c
          end
        else s << @s[@i-1,1]
        end
      end
      raise 'JSON truncated string'
    end
    def value(depth)
      @nodes+=1; raise 'JSON limit' if depth>24 || @nodes>20000; ws
      case byte
      when 34 then string
      when 123,91
        object=byte==123; close=object ? 125 : 93; @i+=1; out=object ? {} : []; ws
        if byte==close then @i+=1; return out; end
        loop do
          if object
            ws; k=string; raise 'JSON duplicate key' if out.has_key?(k); ws; raise 'JSON colon' unless byte==58; @i+=1; out[k]=value(depth+1)
          else out << value(depth+1)
          end
          ws; b=byte; @i+=1; break if b==close; raise 'JSON separator' unless b==44
        end
        out
      else
        rest=@s[@i,32]; raise 'JSON missing value' unless rest
        if rest[0,4]=='true' then @i+=4; true
        elsif rest[0,5]=='false' then @i+=5; false
        elsif rest[0,4]=='null' then @i+=4; nil
        elsif rest =~ /\A-?(?:0|[1-9][0-9]*)/ then n=$&; @i+=n.size; n.to_i
        else raise 'JSON value'
        end
      end
    end
  end
  # Session IPC only. Old native Ruby cannot address some Unicode absolute
  # paths through File/Dir, including the UTF-8 path returned by Dir.pwd itself.
  # Preserve the ordinary route whenever it works; never patch game file APIs.
  class SessionFiles
    def initialize(folder,encoded)
      @folder=folder; @wide=nil; @api={}
      return if File.directory?(folder) || !defined?(Win32API)
      return unless encoded.is_a?(String) && encoded.size>=12 && encoded.size<=4096 && encoded.size%4==0 && encoded =~ /\A[0-9A-Fa-f]+\z/
      raw=[encoded].pack('H*'); units=raw.unpack('v*')
      return unless ((units[0]>=65 && units[0]<=90) || (units[0]>=97 && units[0]<=122)) && units[1]==58 && [47,92].include?(units[2])
      return if units.any? { |c| c<32 || [34,42,60,62,63,124].include?(c) } || units[2,units.size].include?(58)
      segment=[]
      (units[3,units.size]+[92]).each do |c|
        if [47,92].include?(c)
          return if segment==[46] || segment==[46,46]
          segment=[]
        else segment << c
        end
      end
      i=0
      while i<units.size
        c=units[i]
        if c>=0xd800 && c<=0xdbff
          i+=1; return unless i<units.size && units[i]>=0xdc00 && units[i]<=0xdfff
        elsif c>=0xdc00 && c<=0xdfff then return
        end
        i+=1
      end
      @api[:attr]=Win32API.new('kernel32','GetFileAttributesW','P','L')
      @api[:open]=Win32API.new('kernel32','CreateFileW','PLLPLLL','L')
      @api[:size]=Win32API.new('kernel32','GetFileSize','LP','L')
      @api[:read]=Win32API.new('kernel32','ReadFile','LPLPP','I')
      @api[:write]=Win32API.new('kernel32','WriteFile','LPLPP','I')
      @api[:close]=Win32API.new('kernel32','CloseHandle','L','I')
      @api[:move]=Win32API.new('kernel32','MoveFileExW','PPL','I')
      @api[:delete]=Win32API.new('kernel32','DeleteFileW','P','I')
      @api[:first]=Win32API.new('kernel32','FindFirstFileW','PP','L')
      @api[:next]=Win32API.new('kernel32','FindNextFileW','LP','I')
      @api[:find_close]=Win32API.new('kernel32','FindClose','L','I')
      @wide=raw
      @wide=nil unless directory?
    rescue StandardError
      @wide=nil
    end
    def invalid?(handle); handle==0 || handle==-1 || handle==0xffffffff; end
    def path(name=nil)
      return @wide+"\0\0" unless name
      raise IOError,'Invalid session filename' unless name =~ /\A[A-Za-z0-9][A-Za-z0-9_.-]{0,100}\z/ || name=='request-*.json'
      @wide+[92].pack('v')+name.unpack('C*').pack('v*')+"\0\0"
    end
    def directory?
      return File.directory?(@folder) unless @wide
      attr=@api[:attr].call(path); attr!=-1 && attr!=0xffffffff && (attr&16)!=0 && (attr&1024)==0
    end
    def file?(name)
      return File.file?(File.join(@folder,name)) unless @wide
      attr=@api[:attr].call(path(name)); attr!=-1 && attr!=0xffffffff && (attr&16)==0 && (attr&1024)==0
    end
    def read(name,limit)
      raise IOError,'Session read limit' unless limit.is_a?(Integer) && limit>0 && limit<=(name=='startup.bin' ? 6291456 : 1048576)
      unless @wide
        p=File.join(@folder,name); return nil unless File.file?(p) && File.size(p)<=limit
        value=File.open(p,'rb') { |f| f.read(limit+1) }; return value.size<=limit ? value : nil
      end
      return nil unless file?(name)
      handle=@api[:open].call(path(name),0x80000000,7,0,3,128,0); return nil if invalid?(handle)
      begin
        high=[0].pack('L'); size=@api[:size].call(handle,high)
        return nil if size==-1 || size==0xffffffff || high.unpack('L')[0]!=0 || size>limit
        return '' if size==0
        buffer="\0"*size; received=[0].pack('L')
        return nil if @api[:read].call(handle,buffer,size,received,0)==0 || received.unpack('L')[0]!=size
        buffer
      ensure @api[:close].call(handle)
      end
    end
    def write(name,value)
      size=value.respond_to?(:bytesize) ? value.bytesize : value.size
      # Match the host's existing response ceiling; do not shrink the ordinary
      # translation-poll budget when introducing Unicode-path support.
      raise IOError,'Session write limit' if size>8388608
      unless @wide
        temp=File.join(@folder,name+'.tmp'); target=File.join(@folder,name)
        File.open(temp,'wb') { |f| f.write(value) }; File.delete(target) if File.exist?(target); File.rename(temp,target); return true
      end
      temp=path(name+'.tmp'); target=path(name); handle=@api[:open].call(temp,0x40000000,0,0,2,128,0)
      return false if invalid?(handle)
      okay=false
      begin
        written=[0].pack('L'); okay=@api[:write].call(handle,value,size,written,0)!=0 && written.unpack('L')[0]==size
      ensure @api[:close].call(handle)
      end
      okay=okay && @api[:move].call(temp,target,9)!=0
      @api[:delete].call(temp) unless okay
      okay
    end
    def consume_startup
      return unless file?('startup.bin')
      if @wide then @api[:delete].call(path('startup.bin'))
      else File.delete(File.join(@folder,'startup.bin'))
      end
    rescue StandardError
      nil
    end
    def entries
      return Dir.entries(@folder) unless @wide
      buffer="\0"*592; handle=@api[:first].call(path('request-*.json'),buffer)
      return [] if invalid?(handle)
      values=[]
      begin
        loop do
          units=buffer[44,520].unpack('v*'); ending=units.index(0); units=units[0,ending] if ending
          if units.all? { |c| c>0 && c<128 }
            name=units.pack('C*'); values << name if name =~ /\Arequest-[0-9]{1,10}\.json\z/
          end
          raise IOError,'Session directory limit' if values.size>=4096
          break if @api[:next].call(handle,buffer)==0
        end
      ensure @api[:find_close].call(handle)
      end
      values
    end
  end
  @folder=ENV['FUSION_RGSS_SESSION']; @secret=ENV['FUSION_RGSS_SECRET']; @enabled=ENV['FUSION_RGSS_TRANSLATION']=='1'
  @files=SessionFiles.new(@folder,ENV['FUSION_RGSS_SESSION_UTF16_HEX'])
  @opening_health=nil; @opening_pages=[]; @opening_until=Time.now; @opening_source=nil; @opening_pair=nil
  @cache={}; @seen={}; @owners={}; @bytes=0; @epoch=1; @busy=false; @pending=nil; @reply=nil; @last=0; @stopped=false; @dirty=[]; @draws=0; @font_blocked=0; @limited=0
  @mutex=defined?(Mutex) ? Mutex.new : nil; @font_name=nil; @settling={}
  @font_pool={}; @metrics={}; @changed={}; @invalidate_all=false; @custom_font=false
  @independent_font=ENV['FUSION_GAME_FONT_INDEPENDENT']=='1'
  @formatted_alias={}; @paint_forms={}; @paint_results={}
  @role_contract='fusion-character-runtime-1'; @role_enabled=false; @role_serial=0; @role_bindings={}; @role_facts={}
  def self.role_reset(enabled=false)
    # A repeated Disable polls a prior repaint. Requeueing every surface here
    # would keep restorePending positive forever and block the next Prepare.
    @invalidate_all=true if @role_enabled!=enabled || !@role_bindings.empty?
    @role_enabled=enabled; @role_bindings={}; @role_facts={}
  end
  def self.role_actor(name)
    return nil unless name.is_a?(String) && name.size>0 && name.size<=800 && defined?($data_actors) && $data_actors.is_a?(Array) && $data_actors.size<=5000
    token=/\A\\N\[([1-9][0-9]{0,7})\]\z/i.match(name)
    id=token ? token[1].to_i : nil
    unless id
      return nil if name =~ /[\\<>\r\n]/
      $data_actors.each_with_index do |data,n|
        next unless data && data.respond_to?(:id) && data.id==n && n>0 && data.respond_to?(:name)
        live=defined?($game_actors) && $game_actors ? $game_actors.instance_variable_get(:@data) : nil
        actor=live.is_a?(Array) ? live[n] : nil
        label=actor && actor.respond_to?(:name) ? actor.name : data.name
        next unless name==data.name || name==label
        return nil if id && id!=n
        id=n
      end
    end
    return nil unless id && $data_actors[id] && defined?($game_actors) && $game_actors
    actor=$game_actors[id]
    actor && actor.respond_to?(:id) && actor.id==id ? actor : nil
  rescue StandardError
    nil
  end
  def self.role_bind(window,raw,converted)
    return unless window && window.respond_to?(:contents)
    bitmap=window.contents; return unless bitmap && !bitmap.disposed?
    @role_bindings.delete(bitmap.object_id)
    # Author's YEA Ace namewindow protocol, not arbitrary dialogue prefixes.
    return unless @enabled && @role_enabled && defined?($imported) && $imported && $imported['YEA-MessageSystem'] && window.respond_to?(:namebox_escape_characters)
    return unless defined?($game_message) && $game_message && $game_message.respond_to?(:fusion157_all_text) && raw==$game_message.fusion157_all_text
    normalized=raw.gsub(/\e/,'\\').gsub(/\\\\/,"\0")
    names=normalized.scan(/\\N(?:C|R|[1-5])?<([^<>\r\n]{1,800})>/i)
    return unless names.size==1
    actor=role_actor(names[0][0]); return unless actor
    source=utf8(converted)
    # Complete plain paragraphs alone can be painted without resuming a Fiber.
    return unless source && source.unpack('U*').size<=6000 && source !~ /[\\<>\x00-\x09\x0b-\x1f]/ && !source.strip.empty?
    id='rgss:vxace:actor:'+actor.id.to_s; @role_serial+=1
    facts=@role_facts[id] || []
    row={'requestId'=>'r'+@role_serial.to_s,'source'=>source,'characterId'=>id,'displayName'=>actor.name.to_s,'evidence'=>facts[-3,3] || facts.dup}
    facts << source if facts[-1]!=source; facts.shift while facts.size>3; @role_facts[id]=facts if @role_facts.size<256 || @role_facts.has_key?(id)
    @role_bindings[bitmap.object_id]=[window,bitmap,row,nil,false,Time.now+3,raw.dup]
    @seen.delete(raw); @seen.delete(source)
  rescue StandardError
    @role_bindings.delete(bitmap.object_id) if bitmap
  end
  def self.role_live(binding)
    binding && binding[0].contents==binding[1] && !binding[1].disposed? && defined?($game_message) && $game_message && $game_message.respond_to?(:fusion157_all_text) && $game_message.fusion157_all_text==binding[6]
  rescue StandardError
    false
  end
  # The game uses this persisted index to select its message file.
  # Without an index and a matching entry there is no declared runtime language.
  def self.active_text_language
    return '' unless defined?(::Settings::LANGUAGES) && defined?($PokemonSystem) && $PokemonSystem && $PokemonSystem.respond_to?(:language)
    langs=::Settings::LANGUAGES
    index=$PokemonSystem.language
    return '' unless langs.is_a?(Array) && index.is_a?(Integer) && index>=0 && index<langs.size
    entry=langs[index]
    return '' unless entry.is_a?(Array) && entry.size>=2
    code=entry[1]
    return code if code.is_a?(String) && code =~ /\A[a-z]{2,3}(?:[-_][a-z0-9]{2,8})*\z/i
    label=entry[0]
    label.is_a?(String) && label.size<=50 ? label : ''
  rescue StandardError
    ''
  end

  def self.role_poll(q)
    accepted=[]
    @role_bindings.delete_if { |id,binding| !role_live(binding) }
    if @role_enabled && @enabled && q['characterRuntimeContract']==@role_contract && q['characterResults'].is_a?(Array)
      q['characterResults'][0,16].each do |result|
        next unless result.is_a?(Hash)
        binding=@role_bindings.values.find { |b| b[2]['requestId']==result['requestId'] && b[2]['source']==result['source'] && b[2]['characterId']==result['characterId'] }
        next unless binding
        if result['pending']==true then binding[5]=Time.now+3
        elsif result['fallback']==true then binding[3]=nil; binding[4]=true
        else
          target=utf8(result['text']); next unless target && target.unpack('U*').size<=12000 && target !~ /[\\<>\x00-\x09\x0b-\x1f]/ && !target.strip.empty?
          binding[3]=target; binding[4]=false
        end
        accepted << result['requestId']; id=binding[1].object_id; @dirty << id unless @dirty.include?(id)
      end
    end
    {'characterRuntimeContract'=>@role_enabled ? @role_contract : nil,'characterAccepted'=>accepted,'characterRequests'=>@role_enabled && @enabled ? @role_bindings.values[0,16].collect { |b| b[2] } : []}
  end
  def self.role_replay(bitmap,state)
    binding=@role_bindings[bitmap.object_id]
    source=nil; target=nil
    if @role_enabled && role_live(binding)
      source=binding[2]['source']; target=binding[3] || @cache[source]
    elsif visible_message && @visible_message && @visible_message[0].respond_to?(:contents) && @visible_message[0].contents.equal?(bitmap)
      source=@visible_message[3]; target=@cache[source] || speaker_page(source) || paragraph_translation(source)
    end
    return false unless target && target !~ /[\\<>\x00-\x09\x0b-\x1f]/
    rows=state[2]; return false if rows.empty? || rows.any? { |row| row[0]!=:draw_text || (row[1][row[1][0].is_a?(Rect) ? 2 : 5] || 0)!=0 }
    # Exact complete glyph sequence rejects partial pages and unrelated text.
    visible=rows.collect { |row| row[1][row[1][0].is_a?(Rect) ? 1 : 4] }.join
    return false unless visible==source.gsub(/\n/,'')
    rects=rows.collect { |row| a=row[1]; a[0].is_a?(Rect) ? a[0] : Rect.new(a[0],a[1],a[2],a[3]) }
    x=rects.collect { |r| r.x }.min; y=rects.collect { |r| r.y }.min; height=rects[0].height; width=bitmap.width-x
    return false unless height>0 && width>0 && rects.all? { |r| r.height==height }
    # A coloured speaker line and a plain reply are safe only when each
    # logical line maps to exactly one complete, consistently styled row.
    parts=target.split(/\n/,-1); styles=[]
    if rows.any? { |row| font_key(row[2])!=font_key(rows[0][2]) }
      expected=source.split(/\n/); parts=target.split(/\n/)
      return false if expected.size!=parts.size || expected.include?('') || parts.include?('')
      seen=[]; last_x=nil
      rows.each_with_index do |row,i|
        r=rects[i]; n=(r.y-y)/height
        return false unless n<parts.size && r.y==y+n*height
        if n==seen.size
          return false if r.x!=x
          styles << row[2]; seen << ''
        elsif n!=seen.size-1 || r.x<=last_x || font_key(styles[n])!=font_key(row[2])
          return false
        end
        last_x=r.x
        seen[n] << row[1][row[1][0].is_a?(Rect) ? 1 : 4]
      end
      return false unless seen==expected
    end
    plan=[]
    parts.each_with_index do |part,index|
      original=styles[index] || rows[0][2]; bitmap.font=original; lines=[]
      faces=@font_name && mixed_faces(original,part)
      measure=lambda { |value| faces ? run_width(bitmap,faces,value,height,original) : bitmap.text_size(value).width }
      line=''
      part.unpack('U*').each do |cp|
        ch=[cp].pack('U'); if !line.empty? && measure.call(line+ch)>width then lines << line; line=''; end
        line << ch
      end
      lines << line
      fits=(plan.size+lines.size)*height<=bitmap.height-y && lines.all? { |body| measure.call(body)<=width }
      bitmap.font=original
      return false unless fits
      lines.each { |body| plan << [original,body] }
    end
    # The replay already owns the final translation. Apply its font plan
    # without translating the target a second time.
    plan.each_with_index do |entry,n|
      bitmap.font=entry[0]; draw(bitmap,[x,y+n*height,width,height,entry[1]],:translated)
    end
    if @page_finished && !@page_swapped
      delay=((Time.now-@page_finished)*1000).round
      @opening_pages << {'result'=>@opening_source ? 'readyAtFinish' : 'late','ms'=>delay,'text'=>(@visible_message && @visible_message[3])} if @opening_pages.size<512
      @page_swapped=true
    end
    @draws+=1; true
  end
  # Render pacing is owned by Graphics.update in all three native RGSS APIs.
  # Preserve the game's frame_rate; fast-forward its existing Ruby loop rather
  # than scaling process clocks or calling an arbitrary scene method twice.
  @speed_enabled=false; @speed_rate=1; @speed_steps=0; @speed_last_steps=1
  @speed_last_render=nil; @speed_lease=nil; @speed_limited=false; @speed_error=nil
  def self.speed_supported
    Graphics.respond_to?(:fusion157_update) && Graphics.respond_to?(:frame_count) &&
      Graphics.respond_to?(:frame_count=) && Graphics.respond_to?(:frame_rate)
  end
  def self.speed_disable
    @speed_enabled=false; @speed_rate=1; @speed_steps=0; @speed_last_render=nil; @speed_lease=nil
  end
  def self.speed_expire
    now=Time.now
    if @speed_enabled && (!@speed_lease || now<@speed_lease || now-@speed_lease>10)
      speed_disable; @speed_error='RGSS speed authorization expired; original pacing restored.'
    end
  end
  def self.speed_state
    {'supported'=>speed_supported,'enabled'=>@speed_enabled,'speed'=>@speed_rate,
      'minimum'=>1,'maximum'=>100,'integerOnly'=>true,'backend'=>'rgss-update',
      'lastSteps'=>@speed_last_steps,'budgetLimited'=>@speed_limited,
      'frameRate'=>Graphics.respond_to?(:frame_rate) ? Graphics.frame_rate : 0,
      'diagnostic'=>@speed_error.to_s}
  end
  def self.speed_command(q)
    if q['op']=='speedDisable'
      speed_disable
      return speed_state.merge({'restored'=>true,'restorePending'=>0})
    end
    speed_expire
    if q.has_key?('_speed_queued_at')
      now=Time.now; queued=q['_speed_queued_at']
      raise 'RGSS speed request expired before the game resumed.' if now<queued || now-queued>5
    end
    return {'supported'=>false,'enabled'=>false,'fallbackSafe'=>true,'error'=>'RGSS update pacing is unavailable.'} unless speed_supported
    case q['op']
    when 'speedEnable'
      # Probe the reversible same-value assignment before accepting a capability.
      # No engine rate or progress is changed by enabling modification alone.
      unless @speed_enabled
        count=Graphics.frame_count; Graphics.frame_count=count
        raise 'RGSS frame counter is not writable.' unless Graphics.frame_count==count
        if defined?(Win32API)
          module_handle=Win32API.new('kernel32','GetModuleHandleA',['P'],'L')
          raise 'Generic clock speed is already active.' if module_handle.call('FusionSpeed.x86.dll')!=0 || module_handle.call('FusionSpeed.x64.dll')!=0
        end
        @speed_rate=1; @speed_steps=0; @speed_last_render=nil; @speed_error=nil
        @speed_enabled=true
      end
      @speed_lease=Time.now
    when 'speedDisable'
      speed_disable
    when 'gameSpeed'
      raise 'RGSS speed modification is not enabled.' unless @speed_enabled
      if q.has_key?('rate')
        rate=q['rate']; raise 'RGSS speed must be an integer from 1 to 100.' unless rate.is_a?(Integer) && rate>=1 && rate<=100
        if rate!=@speed_rate
          @speed_rate=rate; @speed_steps=0; @speed_last_render=nil; @speed_limited=false
        end
      end
      @speed_lease=Time.now
    end
    speed_state
  rescue StandardError => error
    @speed_error=error.to_s
    raise
  end
  def self.speed_update
    speed_expire
    now=Time.now
    rate=@speed_enabled ? @speed_rate : 1
    @speed_steps+=1
    elapsed=@speed_last_render ? now-@speed_last_render : nil
    limited=elapsed && (elapsed<0 || elapsed>=0.008)
    if rate>1 && @speed_last_render && @speed_steps<rate && !limited
      begin
        count=Graphics.frame_count
        Graphics.frame_count=count+1
        raise 'RGSS frame counter did not advance.' unless Graphics.frame_count==count+1
        return
      rescue StandardError => error
        # A failing optional pacing operation must never stop the game loop.
        speed_disable; @speed_error=error.to_s
      end
    end
    @speed_last_steps=[@speed_steps,1].max; @speed_limited=!!limited && @speed_steps<rate
    @speed_steps=0
    Graphics.fusion157_update
    @speed_last_render=Time.now if @speed_enabled
  end
  def self.sync
    if @mutex
      @mutex.lock
      begin yield
      ensure @mutex.unlock
      end
    else
      # Native RGSS1 embeds Ruby 1.8 without thread.rb's Mutex class. These
      # short assignments contain no I/O or yields; retain an outer critical
      # section if the game's own Ruby code already entered one.
      previous=Thread.critical; Thread.critical=true
      begin yield
      ensure Thread.critical=previous
      end
    end
  end
  def self.diagnostic(error)
    @files.write('bridge-error.txt',(error.class.to_s+': '+error.to_s+"\n"+(error.backtrace || [])[0,8].join("\n"))[0,4096])
  rescue StandardError
    nil
  end
  def self.read(name,limit)
    s=@files.read(name,limit); return nil unless s
    v=Json.new(s).parse; v.is_a?(Hash) && v['secret']==@secret ? v : nil
  rescue StandardError => error
    diagnostic(error) unless error.is_a?(IOError) || error.is_a?(SystemCallError)
    nil
  end
  def self.write(name,value)
    @files.write(name,Json.dump(value))
  rescue StandardError
    false
  end
  def self.utf8(s)
    return nil unless s.is_a?(String) && s.size>0 && s.size<=24000 && !s.include?("\0")
    t=s.dup
    if t.respond_to?(:force_encoding)
      t.force_encoding('UTF-8'); t=s.encode('UTF-8') unless t.valid_encoding?
    else t.unpack('U*')
    end
    t
  rescue StandardError
    nil
  end
  # VX Ace runs each message in its own Fiber and resumes it once per frame.
  # Yield only that Fiber; keep maps, audio, input and window updates live.
  # Sample once per native Input.update, including frames before the new page.
  def self.sample_opening_input
    # VX Ace has no native mouse button in Input. Read only the active game
    # window's left button; ports without Win32API still use their Input mapping.
    if @enabled && defined?(Win32API) && @opening_mouse_api!=false
      begin
        @opening_mouse_api ||= [Win32API.new('user32','GetActiveWindow','','l'),
          Win32API.new('user32','GetForegroundWindow','','l'),Win32API.new('user32','GetKeyState','i','i')]
        active=@opening_mouse_api[0].call
        focused=active!=0 && active==@opening_mouse_api[1].call
        down=focused && (@opening_mouse_api[2].call(1) & 0x8000)!=0
        @mouse_trigger=down && @mouse_focused && @mouse_frames.nil?
        @mouse_frames=down ? (@mouse_frames || -1)+1 : nil
        @mouse_focused=focused
      rescue StandardError
        @opening_mouse_api=false; @mouse_frames=nil; @mouse_trigger=false
      end
    end
    if defined?(Input) && Input.press?(:C)
      @confirm_frames=Input.trigger?(:C) ? 0 : (@confirm_frames || -1)+1
    else
      @confirm_frames=nil
    end
  end
  def self.opening_skip_mode?(window,msg)
    [window,msg,(defined?($game_system) && $game_system)].any? do |owner|
      owner && [:skip_mode?,:skipping?,:auto_skip?,:fast_forward?].any? do |name|
        owner.respond_to?(name) && owner.method(name).arity==0 && owner.send(name)==true
      end
    end
  end
  def self.open_dialogue(window)
    return yield unless @enabled && defined?(Fiber) && (Thread.current[:fusion250_message_owner].equal?(window) || (Fiber.respond_to?(:current) && window.instance_variable_get(:@fiber).equal?(Fiber.current)))
    msg=defined?($game_message) && $game_message
    return yield unless msg && msg.respond_to?(:fusion157_all_text)
    return yield if (msg.respond_to?(:choice?) && msg.choice?) || (msg.respond_to?(:num_input?) && msg.num_input?) || (msg.respond_to?(:item_choice?) && msg.item_choice?) || (msg.respond_to?(:scroll_mode) && msg.scroll_mode)
    return yield if defined?($game_party) && $game_party && $game_party.respond_to?(:in_battle) && $game_party.in_battle
    raw=msg.fusion157_all_text; source=capture(raw); return yield unless source
    @opening_source=source; @visible_message=[window,msg,raw.dup,source]
    @page_finished=nil; @page_swapped=false
    target=@cache[source] || @cache[raw] || speaker_page(source) || paragraph_translation(source)
    skip=(@confirm_frames && @confirm_frames>=24) || (@mouse_frames && @mouse_frames>=24) || opening_skip_mode?(window,msg)
    cached=target && target!=source
    if cached
      @opening_pair=[raw,target]; @page_swapped=true
      window.instance_variable_set(:@line_show_fast,true) if skip
    end
    if skip && @opening_pages.size<512
      @opening_pages << {'result'=>cached ? 'skipTranslated' : 'skipOriginal','ms'=>0,'text'=>source}
    end
    value=yield
    @page_finished=Time.now
    @opening_pages << {'result'=>'observedFinish','text'=>source,'ready'=>!!(target && target!=source)} if !@page_swapped && @opening_pages.size<512
    replay(window.contents,true) if !@page_swapped && window.respond_to?(:contents) && @owners[window.contents.object_id]
    value
  ensure
    if source then @opening_source=nil; @opening_pair=nil; end
  end
  # The native message fiber can return from process_all_text before the player
  # dismisses the page. Keep identity only while the same window owns that text.
  def self.visible_message
    return @opening_source if @opening_source
    layer,msg,raw,source=@visible_message
    return nil unless layer
    if !@enabled || (layer.respond_to?(:disposed?) && layer.disposed?) || (layer.respond_to?(:visible) && !layer.visible) || (layer.respond_to?(:openness) && layer.openness==0) || !defined?($game_message) || !$game_message.equal?(msg) || msg.fusion157_all_text!=raw
      @visible_message=nil
      return nil
    end
    source
  end
  # Only compose a standalone, independently translated speaker label.
  # Preserve the page's line endings, including the terminator added by RGSS.
  def self.speaker_page(source)
    return nil unless source.is_a?(String)
    match=/\A([^\r\n\\<>\x00-\x1f]{2,49})(\r?\n)([^\r\n]+(?:\r?\n[^\r\n]+)*)(\r?\n)?\z/.match(source)
    return nil unless match
    name,sep,body,tail=match.captures
    return nil unless [58,65306].include?(name.unpack("U*").last)
    label=@cache[name]
    line=@cache[body]
    return nil unless label && line && !label.match(/[\r\n]/)
    label+sep+line+tail.to_s
  end
  def self.message_value(raw)
    @opening_pair && @opening_pair[0]==raw ? @opening_pair[1] : raw
  end
  def self.capture(s)
    return nil if @stopped
    t=utf8(s); return nil unless t && t.unpack('U*').size>1 && t.size<=24000 && t.unpack('U*').any? { |c| c>=128 || (c>=65 && c<=90) || (c>=97 && c<=122) }
    @seen[t]=true if @seen.size<2048; t
  rescue StandardError
    nil
  end
  def self.configure_fields(q)
    @field_buckets={}
    @field_words=q['fieldWords'].is_a?(Hash) ? q['fieldWords'] : {}
    Array(q['fieldFormats'])[0,2048].each do |row|
      next unless row.is_a?(Hash)
      parts=row['Parts']; slots=row['Slots']; target=row['Target']
      next unless parts.is_a?(Array) && slots.is_a?(Array) && target.is_a?(Array) &&
        slots.size.between?(1,6) && parts.size==slots.size+1 && parts.all? { |p| p.is_a?(String) } &&
        target.all? { |p| p.is_a?(String) || (p.is_a?(Integer) && p>=0 && p<slots.size) }
      (@field_buckets[parts[0][0,3]]||=[]) << row
    end
  end
  def self.field_value(source)
    return nil unless @field_buckets && !@field_buckets.empty? && source.is_a?(String) && source.size<=480
    answer=nil; rank=-1
    (0..[source.size,3].min).each do |size|
      (@field_buckets[source[0,size]]||[]).each do |row|
        parts=row['Parts']; priority=row['Authored'] ? 1 : 0
        next if priority<rank || source==row['Owner'] || source[0,parts[0].size]!=parts[0]
        offset=parts[0].size; values=[]
        row['Slots'].each_with_index do |slot,i|
          sep=parts[i+1]
          stop=i+1==row['Slots'].size ? source.size-sep.size : source.index(sep,offset)
          break unless stop && stop>offset && stop-offset<=128 && source[stop,sep.size]==sep
          value=source[offset,stop-offset]
          unless value =~ /\A[-+]?[0-9]+(?:\.[0-9]+)?\z/
            break if slot=='%d'
            replacement=@cache[value] || @field_words[value]
            break unless replacement.is_a?(String) && !replacement.empty? && replacement!=value
            value=replacement
          end
          values << value; offset=stop+sep.size
        end
        next unless values.size==row['Slots'].size && offset==source.size
        # Ruby 1.8 has no CLDR plural selector. Let the host handle inflected quantities.
        return nil if row['Category'].is_a?(String)
        if parts[-1].empty?
          pieces=row['Target'].reject { |p| p=='' }
          return nil unless pieces[-1]==values.size-1 && pieces.select { |p| p==values.size-1 }.size==1
        end
        text=row['Target'].collect { |piece| piece.is_a?(Integer) ? values[piece] : piece }.join
        return nil if priority==rank && answer!=text
        answer=text; rank=priority
      end
    end
    answer
  end
  def self.text(s)
    if @enabled && !@stopped && !@cache.has_key?(s)
      local_value=field_value(s)
      return local_value if local_value
    end
    source=capture(s); source && @enabled && @cache[source] ? @cache[source] : s
  end
  # Source identity remains verbatim; these projections are only used for a
  # complete formatted paragraph that has actually been drawn.
  PAINT_CODE=/\\\\|[\\\e](?:[a-z]+(?:\[[^\]\r\n]*\]|<[^>\r\n]*>)?|[.!|><^{}$])|<\/?[a-z][^>\r\n]{0,160}>/i
  def self.paint_key(s)
    s.unpack('U*').reject { |c| (9..13).include?(c) || [32,160,0x1680,0x2028,0x2029,0x202f,0x205f,0x3000,0xfeff].include?(c) || (0x2000..0x200a).include?(c) }.pack('U*')
  end
  def self.paint_value(token)
    t=token.sub(/\A\e/,'\\')
    return '\\' if t=='\\\\'
    return '' if t =~ /\A(?:\\(?:C|I|FS|OC|OW)\[\d+\]|\\[.!|><^{}$]|<\/?(?:WordWrap|br)>|<c(?:2|3)?=[0-9a-f,# ]+>|<\/c(?:2|3)?>)\z/i
    if t =~ /\A\\([NVP])\[(\d+)\]\z/i
      kind=$1.upcase; id=$2.to_i
      case kind
      when 'V' then v=defined?($game_variables) && $game_variables ? $game_variables[id] : nil; return v.nil? ? nil : v.to_s
      when 'N' then actor=defined?($game_actors) && $game_actors ? $game_actors[id] : nil
      when 'P' then actor=defined?($game_party) && $game_party && $game_party.respond_to?(:members) && id>0 ? $game_party.members[id-1] : nil
      end
      return actor && actor.respond_to?(:name) ? actor.name.to_s : nil
    end
    return Vocab.currency_unit.to_s if t =~ /\A\\G\z/i && defined?(Vocab) && Vocab.respond_to?(:currency_unit)
    nil
  rescue StandardError
    nil
  end
  def self.paint_parts(s)
    pieces=['']; tokens=[]
    s.split(/(#{PAINT_CODE.source})/i,-1).each_with_index do |part,i|
      if i%2==0 then pieces[-1]+=part
      else
        value=paint_value(part)
        if value.nil? then pieces << ''; tokens << part
        else pieces[-1]+=value
        end
      end
    end
    [pieces,tokens]
  end
  def self.paragraph(s)
    t=utf8(s); return nil unless t
    pieces,tokens=paint_parts(t)
    return nil unless tokens.empty?
    visible=pieces[0].gsub(/[ \t\r\n]+/,' ').strip
    visible.empty? ? nil : visible
  end
  def self.cache_pair(source,target)
    @changed[source]=true if @cache[source]!=target
    @cache[source]=target
    @paint_results={}
    runtime_code=lambda { |s| (s.scan(PAINT_CODE)).any? { |t| t =~ /\A[\\\e](?:[NPV]\[|G\z)/i || paint_value(t).nil? } }
    if runtime_code.call(source) || runtime_code.call(target)
      @paint_forms[source]=target
      @paint_dynamic_changed=true
    else
      rendered=paragraph(source)
      if rendered
        k=paint_key(rendered); previous=@formatted_alias[k]
        @formatted_alias[k]=previous && previous!=source || previous==false ? false : source
        @changed[k]=true
      end
    end
  end
  def self.paint_captures(pieces,tokens,visible)
    keys=pieces.collect { |p| paint_key(p) }; key=paint_key(visible)
    return keys[0]==key ? {} : nil if tokens.empty?
    return nil if keys[-1].empty? || key[0,keys[0].size]!=keys[0]
    pos=keys[0].size; values={}
    tokens.each_with_index do |token,i|
      literal=keys[i+1]; return nil if literal.empty?
      at=key.index(literal,pos); return nil unless at
      return nil if key.index(literal,at+1)
      # Reinsert the actual spaces inside a substituted name or variable.
      glyphs=visible.unpack('U*'); offsets=[]
      glyphs.each_with_index { |c,j| offsets << j unless paint_key([c].pack('U')).empty? }
      values[token]=at>pos ? glyphs[offsets[pos]..offsets[at-1]].pack('U*') : ''
      pos=at+literal.size
    end
    pos==key.size ? values : nil
  end
  def self.paragraph_translation(source)
    return nil unless source
    frame=defined?(Graphics) && Graphics.respond_to?(:frame_count) ? Graphics.frame_count : nil
    if frame.nil? || frame!=@paint_frame then @paint_results={}; @paint_frame=frame; end
    return @paint_results[source] if @paint_results.has_key?(source)
    raw=@formatted_alias[paint_key(source)]
    return nil if raw==false
    target=raw ? paragraph(@cache[raw]) : nil
    @paint_forms.each do |candidate,text|
      pieces,tokens=paint_parts(candidate)
      captures=paint_captures(pieces,tokens,source)
      next unless captures
      if raw && raw!=candidate then target=nil; break; end
      raw=candidate
      target=text.gsub(PAINT_CODE) { |code| paint_value(code) || captures[code] || '' }
    end
    @paint_results.clear if @paint_results.size>=256
    @paint_results[source]=target
  end
  # Some RGSS message windows expand player names and line breaks before asking
  # the renderer to lay out glyphs. Apply an exact cached message at that boundary.
  def self.with_native_message(window,source)
    target=@enabled && !@stopped && source.is_a?(String) ? @cache[source] : nil
    return yield(source) unless source.is_a?(String) && source.include?("\\n")
    capture(source) if @enabled && !target
    return yield(source) unless target.is_a?(String)
    tokens=/\\(?:pn|[bnr])|[\r\n]/i
    return yield(source) if [source,target].any? { |s| s.gsub(tokens,'') =~ /[\\<>\x00-\x1f]/ }
    return yield(source) unless source.scan(tokens)==target.scan(tokens)
    previous=@native_message_window
    begin
      @native_message_window=window
      yield(target.dup)
    ensure
      @native_message_window=previous
    end
  end
  def self.bind_formatted(args,chars)
    if @native_message_window && @native_message_window.respond_to?(:contents) && @native_message_window.contents.equal?(args[0])
      return chars
    end
    raw=args[5]
    return chars unless raw.is_a?(String) && raw.size<=24000 && chars.is_a?(Array) && chars.size<=6000
    if raw.include?("\n")
      # The engine inserts newline glyphs for both fixed breaks and soft wraps.
      # Match each fixed break to the consumed source text, so a name, menu item
      # or speaker line can never borrow glyph positions from the next source row.
      parts=raw.split(/\r?\n/,-1)
      plain=parts.map { |part| part.strip.empty? ? '' : paragraph(part) }
      if plain.all? && chars.all? { |ch| ch.is_a?(Array) && ch[0].is_a?(String) }
        groups=[[]]; seen=''; index=0
        chars.each do |ch|
          if ch[0]=="\n" && index+1<parts.size && seen==plain[index].gsub(/\s/,'')
            groups << []; index+=1; seen=''; next
          end
          groups[-1] << ch
          seen << ch[0].gsub(/\s/,'')
        end
        if groups.size==parts.size && seen==plain[-1].gsub(/\s/,'')
          groups.each_with_index do |group,n|
            next if group.empty?
            fragment=args.dup; fragment[5]=parts[n]
            bind_formatted(fragment,group)
          end
        end
      end
      return chars
    end
    source=paragraph(args[5]); return chars unless source && source.size<=12000
    return chars unless chars.is_a?(Array) && chars.size>1 && chars.size<=6000 && args[3].is_a?(Numeric) && args[3]>0
    # This is a display-helper contract, not a game-name exception. Preserve
    # every engine character, coordinate and event index. Only attach metadata.
    return chars unless chars.all? { |ch| ch.is_a?(Array) && ch.size>=15 && ch[5]==false && ch[0].is_a?(String) && ch[0].unpack('U*').size==1 && (ch[0] =~ /\s/ || ch.size>=17) && ch[1].is_a?(Numeric) && ch[2].is_a?(Numeric) && ch[3].is_a?(Numeric) && ch[4].is_a?(Numeric) && ch[8].is_a?(Color) }
    return chars if chars.any? { |ch| ch[0] =~ /[\x00-\x09\x0b-\x1f]/ }
    # A clipped measurement is not a complete paragraph; never fit undisplayed
    # source text into the visible prefix or drop it from the cache identity.
    return chars unless paint_key(chars.collect { |ch| ch[0] }.join)==paint_key(source)
    lines=[]; by_y={}; width=0
    chars.each do |ch|
      next if ch[0] =~ /\A\s*\z/
      line=by_y[ch[2]]
      unless line
        line=lines.size; by_y[ch[2]]=line; lines << [ch[1],ch[2],ch[4],0,ch]
      end
      item=lines[line]; item[0]=[item[0],ch[1]].min; item[2]=[item[2],ch[4]].max; item[3]+=1
      width=[width,ch[1]+ch[3]].max
    end
    return chars if lines.empty? || lines.size>64
    binding=[source,lines,[args[3],width-args[1]].min,nil]
    chars.each do |ch|
      line=by_y[ch[2]]
      ch.instance_variable_set(:@fusion162_paragraph,[binding,line]) if line && !(ch[0] =~ /\A\s*\z/)
    end
    capture(source) unless paragraph_translation(source)
    chars
  rescue StandardError
    chars
  end
  PAINT_OPEN=[40,91,123,0xff08,0xff3b,0xff5b,0x300c,0x300e,0x3010,0x3014,0x3008,0x300a,0xab,0x2039,0x201c,0x2018,0x201e,0x201a,0xbf,0xa1]
  PAINT_CLOSE=[46,44,33,63,59,58,41,93,125,37,0x3001,0x3002,0xff0c,0xff01,0xff1f,0xff1b,0xff1a,0xff09,0xff3d,0xff5d,0x300d,0x300f,0x3011,0x3015,0x3009,0x300b,0x201d,0x2019,0xbb,0x203a,0x2026]
  def self.paint_wrap(bitmap,target,width,slots,measure=nil)
    measure ||= lambda { |value| bitmap.text_size(value).width }
    units=[]; space=''; prefix=''; word=''
    add=lambda { |chunk| units << [space,prefix+chunk]; space=''; prefix='' }
    chars=target.unpack('U*'); german_quote=false
    chars.each_with_index do |c,i|
      ch=[c].pack('U')
      if [39,0x2019,45].include?(c) && word!='' && i+1<chars.size && !paint_key([chars[i+1]].pack('U')).empty?
        word+=ch; next
      end
      closing=PAINT_CLOSE.include?(c) || [34,39].include?(c) && space=='' && prefix=='' && (word!='' || !units.empty?) || (c==0x201c && german_quote)
      if c==0x201e then german_quote=true; elsif c==0x201c && closing then german_quote=false; end
      atomic=(0x3005..0x30ff).include?(c) || (0x3400..0x9fff).include?(c) || (0xf900..0xfaff).include?(c) || (0x20000..0x323af).include?(c)
      white=paint_key(ch).empty?
      if white || closing || PAINT_OPEN.include?(c) || [34,39].include?(c) || atomic
        if word!='' then add.call(word); word=''; end
        if white then if prefix=='' then space+=ch; else prefix+=ch; end
        elsif closing && !units.empty? && prefix=='' then units[-1][1]+=space+ch; space=''
        elsif atomic then add.call(ch)
        else prefix+=ch
        end
      else word+=ch
      end
    end
    add.call(word) unless word.empty? && prefix.empty?
    fit=lambda do |limit|
      lines=[]; line=''
      units.each do |separator,unit|
        combined=line.empty? ? unit : line+separator+unit
        if !line.empty? && measure.call(combined)>limit then lines << line; line=unit
        else line=combined
        end
      end
      lines << line unless line.empty?
      lines
    end
    result=fit.call(width)
    if result.size>slots
      low=width; high=[width,measure.call(target).ceil].max
      while high-low>1
        mid=(low+high)/2
        if fit.call(mid).size>slots then low=mid; else high=mid; end
      end
      result=fit.call(high)
    end
    result
  end
  def self.formatted_font(saved,line)
    template=line[4]; font=font_copy(saved)
    font.name=template[12]; font.size=[template[13],line[2]].min
    font.bold=template[6]; font.italic=template[7]
    font
  end
  def self.paragraph_layout(bitmap,binding)
    return nil unless @enabled
    target=paragraph_translation(binding[0]); return nil unless target && target!=binding[0]
    cjk=target.unpack('U*').any? { |c| c>=128 }; return nil if cjk && !@font_name
    key=[target,@font_name,@custom_font]
    previous=binding[3]; return previous[1] if previous && previous[0]==key
    lines=binding[1]
    width=lines.collect { |line| [binding[2]-(line[0]-lines[0][0])-4,1].max }.min
    saved=font_copy(bitmap.font); result=[]
    begin
      first=formatted_font(saved,lines[0])
      faces=mixed_faces(first,target)
      measure=faces && lambda { |value| run_width(bitmap,faces,value,lines[0][2],first) }
      segments=paint_wrap(bitmap,target,width,lines.size,measure)
      lines.each_with_index do |line,index|
        template=line[4].dup; template[0]=segments[index] || ''; template[1]=line[0]; template[2]=line[1]; template[3]=[binding[2]-(line[0]-lines[0][0])-4,1].max
        font=formatted_font(saved,line)
        plan=run_plan(bitmap,mixed_faces(font,template[0]),template[0],line[2],template[3])
        if plan
          # Keep the helper's style, shadow, outline, baseline and event indices.
          # Only the copy passed to the renderer gets run-local coordinates.
          x=line[0]
          result << plan[0].collect do |face,body,advance|
            part=template.dup; part[0]=body; part[1]=x; part[3]=advance
            part[12]=face.name; part[13]=face.size
            x+=advance; part
          end
          next
        end
        font.name=@font_name if cjk || @custom_font
        bitmap.font=font; bitmap.font.name=font.name
        while bitmap.font.size>8 && bitmap.text_size(template[0]).width>template[3]
          bitmap.font.size-=1
        end
        if bitmap.text_size(template[0]).width>template[3] then binding[3]=[key,nil]; return nil; end
        template[12]=font.name; template[13]=bitmap.font.size; result << [template]
      end
    ensure bitmap.font=saved; bitmap.font.name=saved.name
    end
    binding[3]=[key,result]; result
  end
  def self.formatted_emit(bitmap,args,translate)
    receiver,ch=args; info=ch.instance_variable_get(:@fusion162_paragraph); state=@owners[bitmap.object_id]
    layout=translate && info && state ? paragraph_layout(bitmap,info[0]) : nil
    key=info ? [info[0].object_id,info[1]] : nil
    if layout
      painted=state[8] ||= {}; return if painted.has_key?(key) && painted[key]==layout
      painted[key]=layout; draws=layout[info[1]]
    else
      state[8] ||= {} if state
      state[8][key]=nil if state && key
      draws=[ch]
    end
    saved=font_copy(bitmap.font)
    # The original helper leaves the source glyph's style on the bitmap. Match
    # that state, even when this call paints a cached paragraph with a CJK font.
    saved.name=ch[12]; saved.size=ch[13]; saved.bold=ch[6]; saved.italic=ch[7]; saved.color=ch[8]
    was_busy=@busy; @busy=true
    begin
      # Some MKXP builds retain the Ruby name getter separately from the native
      # font copied by Bitmap#font=. Keep the renderer and getter in agreement.
      draws.each do |draw|
        font=font_copy(saved); font.name=draw[12]; font.size=draw[13]; font.bold=draw[6]; font.italic=draw[7]
        bitmap.font=font; bitmap.font.name=font.name
        receiver.send(:fusion162_draw_formatted_char,bitmap,draw)
      end
      @draws+=1 if layout
    ensure bitmap.font=saved; bitmap.font.name=saved.name; @busy=was_busy
    end
    state[7]=true if layout
  end
  def self.display_formatted(receiver,bitmap,ch)
    info=ch.is_a?(Array) ? ch.instance_variable_get(:@fusion162_paragraph) : nil
    return receiver.send(:fusion162_draw_formatted_char,bitmap,ch) if !info || @busy || @stopped
    begin
      capture(info[0][0]) unless paragraph_translation(info[0][0])
      args=[receiver,ch.dup]; tracked=track(bitmap,:fusion162_formatted,args)
      state=@owners[bitmap.object_id]; layout=tracked ? paragraph_layout(bitmap,info[0]) : nil
      key=[info[0].object_id,info[1]]; painted=state && state[8]
      if painted && painted.has_key?(key) && painted[key]!=layout
        replay(bitmap,@enabled)
      else formatted_emit(bitmap,args,tracked && @enabled)
      end
    rescue StandardError => error
      fail_display(error,bitmap)
      receiver.send(:fusion162_draw_formatted_char,bitmap,ch)
    end
  end
  def self.font_copy(font)
    f=Font.new; [:name,:size,:bold,:italic,:shadow,:outline,:color,:out_color].each do |k|
      next unless font.respond_to?(k) && f.respond_to?(k.to_s+'=')
      v=font.send(k); v=Color.new(v.red,v.green,v.blue,v.alpha) if v.is_a?(Color); v=v.dup if v.is_a?(Array)
      f.send(k.to_s+'=',v)
    end; f
  end
  def self.font_key(f)
    c=f.color; o=f.respond_to?(:out_color) ? f.out_color : nil
    [f.name,f.size,f.bold,f.italic,c.red,c.green,c.blue,c.alpha,
      f.respond_to?(:outline) ? f.outline : nil,f.respond_to?(:shadow) ? f.shadow : nil,
      o ? [o.red,o.green,o.blue,o.alpha] : nil]
  end
  def self.saved_font(font)
    key=font_key(font)
    @font_pool.clear if @font_pool.size>=512 && !@font_pool.has_key?(key)
    @font_pool[key] ||= font_copy(font)
  end
  def self.queue_all
    @owners.each { |id,state| @dirty << id unless state[6] || @dirty.include?(id) }
  end
  def self.release(bitmap)
    state=@owners.delete(bitmap.object_id); return unless state
    @settling.delete(bitmap.object_id)
    @dirty.delete(bitmap.object_id)
    state[1].dispose if state[1] && !state[1].disposed?; state[2].each { |x| x[3].dispose if x[3] && !x[3].disposed? }; @bytes-=state[3]
  end
  def self.copy_args(args)
    args.collect { |a| a.is_a?(Rect) ? Rect.new(a.x,a.y,a.width,a.height) : a.is_a?(Color) ? Color.new(a.red,a.green,a.blue,a.alpha) : a.is_a?(String) ? a.dup : a }
  end
  def self.copy_surface(src,depth=0)
    raise 'surface copy limit' if depth>=4 || src.disposed? || @owners.size>=128
    original=@owners[src.object_id]; cost=src.width*src.height*4*(original && original[1] ? 2 : 1)
    raise 'surface memory limit' if cost>16*1024*1024 || @bytes+cost>64*1024*1024
    saved=@busy; @busy=true; held=nil
    begin
      held=src.clone
      state=[held,original && original[1] ? original[1].clone : nil,[],cost,nil,{},true]; @owners[held.object_id]=state; @bytes+=cost
      if original
        original[2].each do |row|
          args=copy_args(row[1]); nested=nil
          if row[3] then nested=copy_surface(row[3],depth+1); args[row[0]==:blt ? 2 : 1]=nested; end
          state[2] << [row[0],args,row[2],nested,row[4]]
        end
      end
      held
    rescue StandardError
      held.dispose if held && !held.disposed?; raise
    ensure @busy=saved
    end
  end
  def self.glyph(row)
    return row[4] if row.size>=5
    return nil unless row[0]==:draw_text
    a=row[1]; i=a[0].is_a?(Rect) ? 1 : 4; s=a[i]
    return nil unless s.is_a?(String) && s.unpack('U*').size==1 && (a[i+1] || 0)==0
    r=a[0].is_a?(Rect) ? a[0] : Rect.new(a[0],a[1],a[2],a[3]); f=row[2]
    [s,r,font_key(f)]
  rescue StandardError
    nil
  end
  def self.glyph_runs(bitmap,rows,start,finish,stable)
    runs=[]; lanes={}
    (start...finish).each do |index|
      part=glyph(rows[index]); next unless part
      if part.size>=5
        advance=part[3]; space=part[4]
      else
        bitmap.font=rows[index][2]
        advance=[bitmap.text_size(part[0]).width,1].max
        space=[bitmap.text_size(' ').width,1].max
      end
      # Shadow/outline passes interleave several copies of each glyph. Treat
      # each baseline and paint style as separate tracks, never as repeated text.
      best=nil; distance=nil; gap=0
      key=[part[2],part[1].y]; active=lanes[key] ||= []
      active.each do |run|
        last=run[2]
        # Glyph bounds can differ (for example g/y versus e/o) in bitmap fonts.
        # The font and baseline identify a line; glyph height does not.
        delta=part[1].x-last[1].x
        next unless delta>=[run[3]*0.5,1].max
        extra=delta-run[3]
        next unless extra>=-1 && extra<=space*1.6+1
        # Preserve paint-pass order across skipped space glyphs. Nearest-x
        # matching swaps two shadow lanes at a word gap.
        score=run[4][-1]
        if distance.nil? || score<distance then best=run; distance=score; gap=extra; end
      end
      if best
        best[1] << ' ' if gap>2 && gap>=space*0.7
        best[1] << part[0]; best[2]=part; best[3]=advance; best[4] << index
        best[5]=[best[5],part[1].height].max
      else
        run=[part,part[0].dup,part,advance,[index],part[1].height]
        runs << run; active << run; active.shift if active.size>16
      end
    end
    plans={}; skipped={}
    runs.each do |run|
      first,source,last,advance,indices=run
      next if indices.size<2
      capture(source) if stable
      r=first[1]; width=last[1].x-r.x+advance
      plans[indices[0]]=[r.x,r.y,width,run[5],source]
      indices[1..-1].each { |index| skipped[index]=indices[0] }
    end
    [plans,skipped]
  end
  def self.plan(bitmap)
    state=@owners[bitmap.object_id]; return [{},{},{}] unless state
    return state[4] if state[4]
    plans={}; skipped={}; sources={}; rows=state[2]; i=0
    while i<rows.size
      if rows[i][0]==:draw_text
        finish=i+1; finish+=1 while finish<rows.size && rows[finish][0]==:draw_text
        p,s=glyph_runs(bitmap,rows,i,finish,true)
        plans.update(p); skipped.update(s)
        p.each_value { |args| sources[args[4]]=true }
        (i...finish).each do |n|
          row=rows[n]; next if glyph(row)
          args=row[1]; source=args[args[0].is_a?(Rect) ? 1 : 4]
          visible=capture(source)
          sources[visible]=true if visible
        end
        i=finish
      elsif rows[i][0]==:fusion162_formatted
        info=rows[i][1][1].instance_variable_get(:@fusion162_paragraph)
        sources[info[0][0]]=true if info; i+=1
      else
        nested=rows[i][3]
        sources.update(plan(nested)[2]) if nested && @owners[nested.object_id]
        i+=1
      end
    end
    state[5]=sources; state[4]=[plans,skipped,sources]
  end
  def self.draw_rows(bitmap,rows,translate,stable)
    i=0; last_font=nil
    all_plans,all_skipped=translate ? plan(bitmap) : [{},{}]
    while i<rows.size
      row=rows[i]
      if row[0]==:draw_text
        finish=i+1; finish+=1 while finish<rows.size && rows[finish][0]==:draw_text
        # Only use a complete paint lane. Never replace cached words inside a
        # longer line or combine independently translated shadow fragments.
        plans={}; skipped={}
        all_plans.each do |n,args|
          next unless n>=i && n<finish && @cache[args[4]]
          plans[n]=args
        end
        if !plans.empty?
          # Recompute membership cheaply from the cached plan's lane owner map.
          all_skipped.each { |n,owner| skipped[n]=true if plans.has_key?(owner) }
        end
        (i...finish).each do |index|
          next if skipped[index]
          item=rows[index]
          if last_font!=item[2] then bitmap.font=item[2]; last_font=item[2]; end
          # A lone character is layout, not a translation request. Whole runs
          # are replaced once per paint layer using their combined rectangle.
          draw(bitmap,plans[index] || item[1],translate && (!glyph(item) || plans[index]),item[5])
        end
        i=finish
      elsif row[0]==:fusion162_formatted
        formatted_emit(bitmap,row[1],translate); i+=1
      else
        replay(row[3],translate) if row[3] && @owners[row[3].object_id]
        bitmap.send(row[0],*row[1]); i+=1
      end
    end
  end
  def self.replay(bitmap,translate)
    state=@owners[bitmap.object_id]; return unless state && state[1] && !bitmap.disposed?
    translate=false if @opening_source && !@page_finished && !@page_swapped && @visible_message && @visible_message[0].respond_to?(:contents) && @visible_message[0].contents.equal?(bitmap)
    saved=font_copy(bitmap.font); was_busy=@busy; @busy=true
    begin
      bitmap.clear; bitmap.blt(0,0,state[1],Rect.new(0,0,bitmap.width,bitmap.height))
      state[8]={}
      stable=!@settling[bitmap.object_id] || Time.now-@settling[bitmap.object_id]>=0.12
      unless translate && role_replay(bitmap,state)
        message_surface=visible_message && @visible_message && @visible_message[0].respond_to?(:contents) && @visible_message[0].contents.equal?(bitmap)
        draw_rows(bitmap,state[2],translate && !message_surface,stable)
      end
      state[7]=translate
    ensure bitmap.font=saved; @busy=was_busy
    end
  end
  # Some menu fonts draw with a tall logical em and a much shorter
  # visible face. Respect the actual row pitch when the replacement
  # face has larger glyphs, without moving the original draw rectangle.
  def self.label_pitch(state,row)
    return if row[0]!=:draw_text || row[4]
    a=row[1]
    if a[0].is_a?(Rect)
      r=a[0]; x=r.x; y=r.y; w=r.width; h=r.height; i=1
    else
      x,y,w,h=a; i=4
    end
    return unless y.is_a?(Numeric) && h.is_a?(Numeric) && h>8 && a[i].is_a?(String) && !a[i].empty?
    lanes=state[10] ||= {}
    key=[x,w,h,a[i+1] || 0,row[2].size]
    old=lanes[key]
    if old
      pitch=(y-old[0]).abs.to_i
      # Adjacent outline / shadow strokes are not separate menu lines.
      if pitch<8
        row[5]=old[1][5]
        return
      end
      if pitch<h && pitch<row[2].size
        prior=old[1]
        prior[5]=[prior[5] || pitch,pitch].min
        row[5]=pitch
      end
    end
    lanes[key]=[y,row]
  end
  def self.track(bitmap,op,args)
    return if @busy || @stopped || bitmap.disposed?
    state=@owners[bitmap.object_id]
    if op==:clear then release(bitmap); return; end
    source=op==:blt ? args[2] : op==:stretch_blt ? args[1] : nil
    return unless op==:draw_text || op==:fusion162_formatted || state || (source && @owners[source.object_id])
    # A continuing typewriter must append to original pixels, not to the
    # previously translated line. This happens once, never once per character.
    if state && state[7] && op!=:fusion162_formatted
      replay(bitmap,false); state[7]=false
    end
    if !state
      cost=bitmap.width*bitmap.height*4
      if cost>16*1024*1024 || @bytes+cost>64*1024*1024 || @owners.size>=128 then @limited+=1; return; end
      @busy=true
      begin base=bitmap.clone
      ensure @busy=false
      end
      state=[bitmap,base,[],cost,nil,{},false,false]; @owners[bitmap.object_id]=state; @bytes+=cost
    end
    copied=copy_args(args)
    held=nil
    if [:blt,:stretch_blt].include?(op)
      index=op==:blt ? 2 : 1
      begin held=copy_surface(copied[index]); copied[index]=held
      rescue StandardError
        held=nil
      end
      unless held
        replay(bitmap,false); release(bitmap); @limited+=1; return
      end
    end
    if state[2].size>=2048
      held.dispose if held; replay(bitmap,false); release(bitmap); @limited+=1; return
    end
    row=[op,copied,op==:draw_text ? saved_font(bitmap.font) : nil,held]
    part=glyph(row)
    if part
      key=[part[2][0,4],part[0]]
      @metrics.clear if @metrics.size>=4096 && !@metrics.has_key?(key)
      advance=@metrics[key] ||= [bitmap.text_size(part[0]).width,1].max
      space_key=[part[2][0,4],' ']
      space=@metrics[space_key] ||= [bitmap.text_size(' ').width,1].max
      part += [advance,space]
    end
    row << part; label_pitch(state,row); state[2] << row; state[4]=nil
    if op==:fusion162_formatted
      info=args[1].instance_variable_get(:@fusion162_paragraph)
      state[5][info[0][0]]=true if info
      state[8] ||= {}
      return true
    end
    # A one-character typewriter needs a settling interval. A complete
    # label on the same options screen can be redrawn on the next tick.
    @settling[bitmap.object_id]=Time.now if op==:draw_text && part
    @dirty << bitmap.object_id unless @dirty.include?(bitmap.object_id)
    true
  end
  # Query the actual selected face, never infer glyph support from width.
  # Unknown faces and complex shaping retain the whole-line renderer.
  def self.covered_glyphs(font,points)
    return nil unless defined?(Win32API)
    family=font.name
    family=family.find { |n| Font.exist?(n) } if family.is_a?(Array)
    return nil unless family.is_a?(String) && !family.empty? && !family.include?("\0")
    units=family.unpack('U*')
    return nil if units.size>31 || units.any? { |v| v>65535 }
    @face_maps||={}
    key=[family,font.bold,font.italic]
    @face_maps.clear if @face_maps.size>=64 && !@face_maps.has_key?(key)
    map=@face_maps[key]||={}
    pending=points.uniq.reject { |c| map.has_key?(c) }
    return map if pending.empty?
    @gdi||={
      :dc=>Win32API.new('gdi32','CreateCompatibleDC','L','L'),
      :font=>Win32API.new('gdi32','CreateFontIndirectW','P','L'),
      :select=>Win32API.new('gdi32','SelectObject','LL','L'),
      :name=>Win32API.new('gdi32','GetTextFaceW','LLP','L'),
      :glyph=>Win32API.new('gdi32','GetGlyphIndicesW','LPLPL','L'),
      :release=>Win32API.new('gdi32','DeleteObject','L','I'),
      :close=>Win32API.new('gdi32','DeleteDC','L','I')}
    dc=@gdi[:dc].call(0);return nil if dc==0
    face=0;prev=0
    begin
      desc=[-24,0,0,0,font.bold ? 700 : 400].pack('l5')+[font.italic ? 1 : 0,0,0,1,0,0,0,0].pack('C8')+(units+[0]*32)[0,32].pack('v*')
      face=@gdi[:font].call(desc);return nil if face==0
      prev=@gdi[:select].call(dc,face);return nil if prev==0 || prev==0xffffffff
      actual="\0"*128
      return nil if @gdi[:name].call(dc,64,actual)<=0
      return nil unless actual.unpack('v*')[0,units.size+1]==units+[0]
      indices="\0"*(pending.size*2)
      return nil unless @gdi[:glyph].call(dc,pending.pack('v*'),pending.size,indices,1)==pending.size
      map.clear if map.size+pending.size>8192
      indices.unpack('v*').each_with_index { |g,i| map[pending[i]]=g!=0 && g!=65535 }
      map
    ensure
      @gdi[:select].call(dc,prev) if prev!=0 && prev!=0xffffffff
      @gdi[:release].call(face) if face!=0
      @gdi[:close].call(dc)
    end
  rescue StandardError
    nil
  end
  # Check coverage up front for the paragraph. Width probes and final draws then use the
  # same two faces, including the game's bold/italic settings.
  def self.mixed_faces(original,value)
    return nil if @custom_font || !@font_name
    points=value.unpack('U*')
    return nil if points.empty? || points.size>2048
    return nil if points.any? { |c| c<32 || c>65535 || (768..879).include?(c) ||
      (1424..8191).include?(c) || (8203..8207).include?(c) || (8400..8447).include?(c) ||
      c==12441 || c==12442 || (65024..65039).include?(c) }
    covered=covered_glyphs(original,points)
    return nil if !covered || points.any? { |c| !covered.has_key?(c) }
    base=font_copy(original); alt=font_copy(original); alt.name=@font_name
    [base,alt,covered,base.size]
  end
  def self.run_plan(bitmap,faces,value,height,limit=nil)
    return nil unless faces && height>=8 && !value.empty?
    base,alt,covered,size=faces
    parts=[]
    value.unpack('U*').each do |c|
      return nil unless covered.has_key?(c)
      face=covered[c] ? base : alt
      parts << [face,[]] if parts.empty? || !parts[-1][0].equal?(face)
      return nil if parts.size>80
      parts[-1][1] << c
    end
    parts.each { |p| p[1]=p[1].pack('U*') }
    size=[size,height].min
    loop do
      width=0
      parts.each do |p|
        f=p[0]; f.size=size; bitmap.font=f; bitmap.font.name=f.name
        p[2]=bitmap.text_size(p[1]).width
        return nil if p[2]<=0
        width+=p[2]
      end
      return [parts,width] if !limit || width<=limit
      return nil if size<=8
      size-=1
    end
  end
  def self.run_width(bitmap,faces,value,height,original)
    plan=run_plan(bitmap,faces,value,height)
    return plan[1] if plan
    bitmap.font=original; bitmap.font.name=original.name
    bitmap.text_size(value).width
  end
  def self.mixed_label(bitmap,rect,alignment,original,value,pitch=nil)
    return false if rect.width<=0 || ![0,1,2].include?(alignment)
    faces=mixed_faces(original,value)
    # Some RGSS renderers squeeze split fallback runs even when text_size
    # reports the correct advance. Keep an East Asian label (including short
    # Latin key hints) in one original rectangle when it needs fallback.
    if faces
      wide=0; other=0; fallback=false
      value.unpack('U*').each do |c|
        if (0x3040..0x30ff).include?(c) || (0x3400..0x9fff).include?(c) || (0xac00..0xd7af).include?(c)
          wide+=1
          fallback=true unless faces[2][c]
        elsif c!=32 && !(0x3000..0x303f).include?(c) && !(0xff01..0xff0f).include?(c) && !(0xff1a..0xff20).include?(c)
          other+=1
        end
      end
      return false if fallback && wide>other
    end
    plan=run_plan(bitmap,faces,value,pitch || rect.height,rect.width)
    return false unless plan
    x=rect.x+(rect.width-plan[1])*alignment/2
    plan[0].each do |font,body,width|
      bitmap.font=font; bitmap.font.name=font.name
      bitmap.fusion157_draw_text(Rect.new(x,rect.y,width,rect.height),body,0)
      x+=width
    end
    true
  end
  def self.draw(bitmap,args,translate=true,pitch=nil)
    return bitmap.fusion157_draw_text(*args) if @stopped
    copy=args.dup; index=copy[0].is_a?(Rect) ? 1 : 4; source=copy[index]
    translated=translate && translate!=:translated && @enabled ? text(source) : source
    changed=translate==:translated || translated!=source
    result=if translated.is_a?(String) && (changed || (@custom_font && @independent_font))
      original=font_copy(bitmap.font); f=font_copy(original)
      if @custom_font || translated.unpack('U*').any? { |c| c>=128 }
        if @font_name then f.name=@font_name
        else @font_blocked+=1; return bitmap.fusion157_draw_text(*args)
        end
      end
      rect=copy[0].is_a?(Rect) ? copy[0] : Rect.new(copy[0],copy[1],copy[2],copy[3]); copy[index]=translated
      begin
        unless changed && mixed_label(bitmap,rect,copy[index+1] || 0,original,translated,pitch)
          bitmap.font=f; bitmap.font.name=f.name; f=bitmap.font; f.size=[f.size,pitch || rect.height].min if changed && rect.height>=8
          while changed && f.size>8 && bitmap.text_size(translated).width>rect.width && rect.width>0
            f.size-=1
          end
          bitmap.fusion157_draw_text(*copy)
        end
        @draws+=1
      ensure bitmap.font=original; bitmap.font.name=original.name
      end
    else bitmap.fusion157_draw_text(*copy)
    end
    @owners[bitmap.object_id][9]=@custom_font && @independent_font if @owners[bitmap.object_id]
    result
  end
  def self.fail_display(error,bitmap=nil)
    diagnostic(error) unless @failure
    @failure='A display operation could not be refreshed; original text is retained.'
    @visible_message=nil; @enabled=false; @cache={}; @formatted_alias={}; @paint_forms={}; @paint_results={}; @epoch+=1; @dirty=@owners.keys
    if bitmap
      begin replay(bitmap,false)
      rescue StandardError
        nil
      ensure
        begin release(bitmap)
        rescue StandardError
          nil
        end
        @dirty.delete(bitmap.object_id)
      end
    end
    nil
  end
  def self.display_draw(bitmap,args)
    return bitmap.fusion157_draw_text(*args) if @busy || @stopped
    tracked=false
    begin
      start_session if @await_graphics
      i=args[0].is_a?(Rect) ? 1 : 4; capture(args[i]); tracked=track(bitmap,:draw_text,args)
      draw(bitmap,args,tracked && args[i].is_a?(String) && args[i].unpack('U*').size>1,tracked ? @owners[bitmap.object_id][2][-1][5] : nil)
      @owners[bitmap.object_id][7]=true if tracked && @enabled && @cache[args[i]] && !glyph(@owners[bitmap.object_id][2][-1])
    rescue StandardError => error
      state=@owners[bitmap.object_id]
      state[2].pop if tracked && state
      fail_display(error,bitmap)
      # The game's original operation remains authoritative, including its
      # own argument errors. Only the optional translation step falls back.
      bitmap.fusion157_draw_text(*args)
    end
  end
  def self.mutate(bitmap,op,args)
    return bitmap.send(('fusion157_'+op.to_s).to_sym,*args) if @busy || @stopped
    begin tracked=track(bitmap,op,args)
    rescue StandardError => error
      fail_display(error,bitmap); tracked=false
    end
    source=op==:blt ? args[2] : op==:stretch_blt ? args[1] : nil
    if !tracked && source && @owners[source.object_id]
      begin replay(source,false)
      rescue StandardError => error
        fail_display(error,source)
      end
      begin bitmap.send(('fusion157_'+op.to_s).to_sym,*args)
      ensure
        begin replay(source,@enabled)
        rescue StandardError => error
          fail_display(error,source)
        end
      end
    else bitmap.send(('fusion157_'+op.to_s).to_sym,*args)
    end
  end
  def self.hooks
    formatted=Object.private_method_defined?(:getFormattedText) || Object.method_defined?(:getFormattedText)
    drawing=Object.private_method_defined?(:drawSingleFormattedChar) || Object.method_defined?(:drawSingleFormattedChar)
    if formatted && drawing && Object.private_method_defined?(:pbMessageDisplay) && !Object.private_method_defined?(:fusion_native_message_display)
      Object.class_eval do
        alias_method :fusion_native_message_display,:pbMessageDisplay
        def pbMessageDisplay(window,message,*args,&block)
          FusionRgss157.with_native_message(window,message) do |display|
            fusion_native_message_display(window,display,*args,&block)
          end
        end
        private :fusion_native_message_display,:pbMessageDisplay
      end
    end
    if formatted && drawing && !Object.private_method_defined?(:fusion162_get_formatted_text)
      Object.class_eval do
        alias_method :fusion162_get_formatted_text,:getFormattedText
        alias_method :fusion162_draw_formatted_char,:drawSingleFormattedChar
        def getFormattedText(*args)
          chars=fusion162_get_formatted_text(*args)
          FusionRgss157.bind_formatted(args,chars)
        end
        def drawSingleFormattedChar(bitmap,ch)
          FusionRgss157.display_formatted(self,bitmap,ch)
        end
        private :fusion162_get_formatted_text,:fusion162_draw_formatted_char,:getFormattedText,:drawSingleFormattedChar
      end
    end
    if defined?(Window_Base) && Window_Base.method_defined?(:convert_escape_characters) && !Window_Base.method_defined?(:fusion157_convert_escape)
      Window_Base.class_eval do
        alias_method :fusion157_convert_escape,:convert_escape_characters
        def convert_escape_characters(text); FusionRgss157.capture(text); fusion157_convert_escape(text); end
      end
    end
    if defined?(Game_Message) && Game_Message.method_defined?(:all_text) && !Game_Message.method_defined?(:fusion157_all_text)
      Game_Message.class_eval do
        alias_method :fusion157_all_text,:all_text
        def all_text; value=fusion157_all_text; FusionRgss157.capture(value); FusionRgss157.message_value(value); end
      end
    end
    if defined?(Input) && defined?(Window_Message) && Window_Message.method_defined?(:fiber_main) && !Input.respond_to?(:fusion251_update)
      class << Input
        alias_method :fusion251_update,:update
        def update
          result=fusion251_update
          FusionRgss157.sample_opening_input
          result
        end
      end
    end
    if defined?(Window_Message) && Window_Message.method_defined?(:fiber_main) && !Window_Message.method_defined?(:fusion250_fiber_main)
      Window_Message.class_eval do
        alias_method :fusion250_fiber_main,:fiber_main
        def fiber_main
          previous=Thread.current[:fusion250_message_owner]
          Thread.current[:fusion250_message_owner]=self
          begin; fusion250_fiber_main
          ensure; Thread.current[:fusion250_message_owner]=previous
          end
        end
      end
    end
    if defined?(Window_Message) && Window_Message.method_defined?(:process_all_text) && !Window_Message.method_defined?(:fusion250_process_all_text)
      Window_Message.class_eval do
        alias_method :fusion250_process_all_text,:process_all_text
        def process_all_text
          FusionRgss157.open_dialogue(self) { fusion250_process_all_text }
        end
      end
    end
    if defined?(Window_Message) && Window_Message.method_defined?(:convert_escape_characters) && !Window_Message.method_defined?(:fusion135_role_convert)
      Window_Message.class_eval do
        alias_method :fusion135_role_convert,:convert_escape_characters
        def convert_escape_characters(text)
          value=fusion135_role_convert(text)
          FusionRgss157.role_bind(self,text,value)
          value
        end
      end
    end
  end
  def self.refresh(before_frame=false)
    deadline=Time.now+0.004
    remaining=@dirty.size
    until @dirty.empty? || remaining<=0 || (!before_frame && Time.now>deadline)
      remaining-=1
      id=@dirty.shift; state=@owners[id]; next unless state
      if state[0].disposed? then release(state[0]); next; end
      if @enabled && @settling[id] && Time.now-@settling[id]<0.12
        @dirty << id; next
      end
      if @enabled
        sources=plan(state[0])[2]
        sources.each_key { |source| capture(source) unless paragraph_translation(source) }
        replay(state[0],true) if (@visible_message && visible_message && @visible_message[0].respond_to?(:contents) && @visible_message[0].contents.equal?(state[0]) && @cache[@visible_message[3]]) || role_live(@role_bindings[id]) || (@custom_font && @independent_font) || state[9] || sources.keys.any? { |source| @cache.has_key?(source) || (state[8] && paragraph_translation(source)) }
      elsif (@custom_font && @independent_font) || state[9] || state[7] || state[2].any? { |row| row[3] }
        replay(state[0],false)
      end
    end
  end
  # RGSS2 embeds Ruby 1.8.1, where Array#shift only takes zero arguments.
  # Swap out the queue so later observations cannot change a pending reply.
  def self.take_opening_pages()
    pages=@opening_pages
    @opening_pages=[]
    pages
  end
  def self.dispatch(q)
    result={'epoch'=>@epoch}; ok=true
    if @waiting_for_disable && ['translationPrepare','translationEnable','translationApply'].include?(q['op'])
      return {'id'=>q['id'],'secret'=>@secret,'ok'=>true,'result'=>{'epoch'=>@epoch,'stale'=>true,'enabled'=>false}}
    end
    @waiting_for_disable=false if q['op']=='translationDisable'
    if ['translationPrepare','translationDisable'].include?(q['op'])
      configure_fields({})
    elsif ['translationPoll','translationEnable'].include?(q['op']) && q['fieldFormats'].is_a?(Array) && (!q.has_key?('epoch') || q['epoch']==@epoch)
      configure_fields(q)
    end
    case q['op']
    when 'fontPreferences'
      mode=q['mode']; raise 'Invalid font mode' unless ['default','custom'].include?(mode)
      selected=mode=='custom' ? q['family'].to_s : @default_font_name
      if mode=='custom'
        raise 'Choose an installed font' if selected.empty? || selected.length>256 || selected =~ /[\x00-\x1f]/ || !Font.exist?(selected)
      end
      @font_name=selected; @custom_font=mode=='custom'; @font_pool={}; @metrics={}
      previous_independent=@independent_font; @independent_font=q['independent']==true
      @invalidate_all=true if @enabled || @independent_font || previous_independent
      result={'accepted'=>true,'mode'=>mode,'enabled'=>@enabled,'independent'=>@independent_font,'writebackPending'=>@enabled || @independent_font || previous_independent,'restorePending'=>(@enabled || @independent_font || previous_independent) && mode=='default','restartRequired'=>false}
    when 'speedEnable','speedDisable','gameSpeed' then result=speed_command(q)
    when 'translationPrepare'
      @epoch+=1; @seen={}; unless q['preserveStartup'] then @cache={}; @formatted_alias={}; @paint_forms={}; @paint_results={}; @enabled=false; end
      role_reset(q['characterRuntimeContract']==@role_contract)
      @invalidate_all=true; result={'epoch'=>@epoch,'fieldFormats'=>true,'characterRuntimeContract'=>@role_enabled ? @role_contract : nil}
    when 'translationEnable'
      @opening_keep=q['openingKeep']; @opening_health=q['liveFill']==false ? nil : q['openingHealthy']; @opening_until=Time.now+1.2
      @enabled=true; @invalidate_all=true
    when 'translationDisable'
      role_reset(false)
      if @enabled || !@cache.empty? then @enabled=false; @epoch+=1; @cache={}; @formatted_alias={}; @paint_forms={}; @paint_results={}; @invalidate_all=true; end
      result={'revealReport'=>{'pages'=>take_opening_pages},'epoch'=>@epoch,'restored'=>@dirty.empty? && !@invalidate_all,'restorePending'=>@dirty.size+(@invalidate_all ? 1 : 0)}
    when 'translationPoll'
      if q.has_key?('openingHealthy') then @opening_keep=q['openingKeep']; @opening_health=q['liveFill']==false ? nil : q['openingHealthy']; @opening_until=Time.now+1.2; end
      roles=role_poll(q)
      @role_bindings.each_value do |binding|
        if @role_enabled && !binding[4] && Time.now<=binding[5]
          @seen.delete(binding[2]['source']); @seen.delete(binding[6])
        end
      end
      texts=@seen.keys[0,128]; texts=([@opening_source]+texts).uniq[0,128] if @opening_source && @seen.has_key?(@opening_source); texts.each { |t| @seen.delete(t) }
      result={'revealReport'=>{'pages'=>take_opening_pages},'currentMessage'=>visible_message,'epoch'=>@epoch,'enabled'=>@enabled,'activeTextLanguage'=>active_text_language,'texts'=>texts,'ahead'=>[],'writebacksConfirmed'=>@draws,'fontBlockedBindings'=>@font_blocked,'writebackPending'=>@dirty.size,'runtimeWarning'=>@failure || (@limited>0 ? 'Some drawing surfaces exceeded the refresh limit; original text is retained.' : '')}
      result.update(roles)
    when 'translationApply'
      stored=0
      if q['epoch']==@epoch && q['entries'].is_a?(Array)
        q['entries'][0,128].each do |pair|
          next unless pair.is_a?(Hash); source=utf8(pair['source']); target=utf8(pair['text']); next unless source && target && (@cache.has_key?(source) || @cache.size<100000)
          cache_pair(source,target); stored+=1
        end
      end
      result={'epoch'=>@epoch,'stored'=>stored,'stale'=>q['epoch']!=@epoch}
    when 'translationState' then result={'epoch'=>@epoch,'enabled'=>@enabled,'entries'=>@cache.size,'writebacksConfirmed'=>@draws,'fontBlockedBindings'=>@font_blocked,'font'=>@font_name.to_s,'limitedSurfaces'=>@limited}
    else ok=false; result={'message'=>'Unsupported RGSS translation operation.'}
    end
    {'secret'=>@secret,'id'=>q['id'],'ok'=>ok,'result'=>result}
  rescue StandardError => error
    {'secret'=>@secret,'id'=>q['id'],'ok'=>false,'result'=>{'message'=>error.to_s[0,500]}}
  end
  def self.tick
    return if @stopped
    start_session if @await_graphics
    Thread.pass
    restore_before_frame=false
    if @files.file?('restore-intent.json')
      intent=read('restore-intent.json',2048)
      if intent && intent['secret']==@secret && intent['token'].is_a?(String) && intent['token']!=@last_restore_token
        @last_restore_token=intent['token']; @waiting_for_disable=true; restore_before_frame=true
        role_reset(false); @enabled=false; @epoch+=1; @cache={}; @formatted_alias={}; @paint_forms={}; @paint_results={}; @invalidate_all=true
      end
    end
    q=nil; responded=false; sync { q=@pending }
    if q
      if q['op']=='stop'
        speed_disable
        @visible_message=nil; @enabled=false; @cache={}; @formatted_alias={}; @paint_forms={}; @paint_results={}; @dirty=@owners.keys; @closing=true
        sync { @pending=nil }
      else
        response=dispatch(q); sync { @reply=response; @pending=nil }; responded=true
      end
    end
    hooks
    if @invalidate_all
      @invalidate_all=false; queue_all
    end
    changes=@changed; @changed={}; dynamic=@paint_dynamic_changed; @paint_dynamic_changed=false
    unless changes.empty?
      if visible_message && @visible_message && changes.has_key?(@visible_message[3]) && @visible_message[0].respond_to?(:contents)
        surface=@visible_message[0].contents; id=surface.object_id
        @dirty << id if @owners[id] && !@dirty.include?(id)
      end
      @owners.each do |id,state|
        next if state[6]
        # A status icon or cursor blit can invalidate the drawing plan between
        # the first frame and receipt of a translation. Keep that bitmap queued.
        if !state[4] && !state[8]
          @dirty << id unless @dirty.include?(id)
          next
        end
        @dirty << id if !@dirty.include?(id) && state[5].keys.any? { |source| changes.has_key?(source) || changes.has_key?(paint_key(source)) || (dynamic && paragraph_translation(source)) }
      end
    end
    @settling.keys.each do |id|
      if Time.now-@settling[id]>=0.12
        @settling.delete(id); @dirty << id unless @dirty.include?(id)
      end
    end
    refresh(restore_before_frame)
    if @closing && @dirty.empty?
      @owners.values.dup.each { |state| release(state[0]) }; @stopped=true
    end
  rescue StandardError => error
    fail_display(error)
    if q && q['id'] && !responded
      sync { @reply={'secret'=>@secret,'id'=>q['id'],'ok'=>false,'result'=>{'message'=>'RGSS display refresh failed: '+error.class.to_s}}; @pending=nil }
    end
  end
  # Length-prefixed UTF-8 avoids a byte-by-byte JSON scan on Ruby 1.8.
  def self.load_startup
    data=@files.read('startup.bin',6291456)
    return unless data && data.size>=72 && data[0,68]=='FRG2'+@secret
    count=data[68,4].unpack('V')[0]; return if count>32768
    offset=72; rows=[]
    count.times do
      return if offset+8>data.size
      n,m=data[offset,8].unpack('VV'); offset+=8
      return if n<1 || m<1 || n>24000 || m>24000 || offset+n+m>data.size
      source=utf8(data[offset,n]); target=utf8(data[offset+n,m]); return unless source && target
      rows << [source,target]; offset+=n+m
    end
    return unless offset==data.size
    rows.each { |s,t| cache_pair(s,t) }
    @dirty=@owners.keys
    @files.consume_startup
    count
  rescue StandardError => error
    diagnostic(error)
    nil
  end
  def self.start
    return unless @secret =~ /\A[0-9A-Fa-f]{64}\z/ && @files.directory?
    ['Noto Sans CJK SC','Microsoft YaHei','SimHei','SimSun'].each { |name| if Font.exist?(name) then @font_name=name; break; end }
    @default_font_name=@font_name
    selected=ENV['FUSION_GAME_FONT_FAMILY'].to_s
    if !selected.empty? && selected.length<=256 && Font.exist?(selected)
      @font_name=selected; @custom_font=true
    end
    class << Graphics
      alias_method :fusion157_update,:update
      def update; FusionRgss157.tick; FusionRgss157.speed_update; end
    end
    Bitmap.class_eval do
      alias_method :fusion157_draw_text,:draw_text
      def draw_text(*args)
        FusionRgss157.display_draw(self,args)
      end
      [:blt,:stretch_blt,:fill_rect,:gradient_fill_rect,:clear_rect,:clear,:set_pixel,:hue_change,:blur,:radial_blur].each do |op|
        next unless method_defined?(op); alias_method ('fusion157_'+op.to_s).to_sym,op
        define_method(op) { |*args| FusionRgss157.mutate(self,op,args) }
      end
      alias_method :fusion157_dispose,:dispose
      def dispose
        begin FusionRgss157.release(self)
        rescue StandardError => error
          FusionRgss157.fail_display(error)
        ensure fusion157_dispose
        end
      end
    end
    # On native VX Ace this method may run inside the Ruby line tracer.
    # Wait until a real graphics operation before allocating the startup
    # dictionary or starting IPC. Finish before the first text draw.
    if ENV['FUSION_RGSS_FIRST_FRAME']=='1'
      @await_graphics=true
    else
      start_session
    end
  end
  def self.start_session
    @await_graphics=false
    load_startup if @enabled
    Thread.new do
      begin
      hello={'secret'=>@secret,'protocol'=>157,'engine'=>'rgss','pid'=>Process.pid,'ruby'=>RUBY_VERSION,'font'=>@font_name.to_s}
      until @stopped
        write('hello.json',hello) unless @hello
        @hello=true if @files.file?('hello.json')
        reply=nil; sync { reply=@reply }
        if reply && write('response-'+reply['id'].to_s+'.json',reply)
          @last=reply['id']; sync { @reply=nil }
        end
        if read('stop.json',1024)
          sync { @pending={'op'=>'stop'} } unless @closing
        elsif !@reply && !@pending
          candidates=@files.entries.select { |n| n =~ /\Arequest-[0-9]{1,10}\.json\z/ && n[8,n.size-13].to_i>@last }
          name=candidates.max { |a,b| a[8,a.size-13].to_i <=> b[8,b.size-13].to_i }
          q=name ? read(name,262144) : nil
          if q && q['id'].is_a?(Integer) && q['id']>@last && q['op'].is_a?(String)
            # IPC and cache receipts do not depend on a focused graphics window.
            # All Bitmap and Font operations remain on the game render thread.
            if ['speedEnable','speedDisable','gameSpeed','fontPreferences'].include?(q['op'])
              # Graphics APIs must run on the render thread, including capability
              # probes and readback. Never acknowledge a merely queued change.
              q['_speed_queued_at']=Time.now unless q['op']=='fontPreferences'
              sync { @pending=q }
            else
              response=dispatch(q); sync { @reply=response }
            end
          end
        end
        sleep(0.03)
      end
      rescue StandardError => error
        speed_disable
        sync { @pending=nil }
        diagnostic(error)
      end
    end
  end
end
begin
  if defined?(Bitmap) && Bitmap.method_defined?(:draw_text) && defined?(Font) && Font.respond_to?(:exist?) && defined?(Graphics) && Graphics.respond_to?(:update)
    FusionRgss157.start
  else
    # Native RGSS creates its graphics classes inside GameMain. Bootstrap at
    # the first Ruby event after those classes exist, before game text draws.
    set_trace_func proc { |event,file,line,id,context,kind|
      if event=='line' && defined?(Bitmap) && Bitmap.method_defined?(:draw_text) && defined?(Font) && Font.respond_to?(:exist?) && defined?(Graphics) && Graphics.respond_to?(:update)
        set_trace_func nil
        begin FusionRgss157.start
        rescue StandardError => error
          FusionRgss157.diagnostic(error)
        end
      end
    }
  end
rescue StandardError => error
  FusionRgss157.diagnostic(error)
  # Original game startup still proceeds if the optional bridge cannot start.
end
end
