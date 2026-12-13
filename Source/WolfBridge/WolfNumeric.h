#pragma once
#include <algorithm>
#include <array>
#include <atomic>
#include <memory>
#include <string>
#include <vector>

namespace WolfCache {
class NumericFormats {
    struct Row {
        std::string owner;
        std::vector<std::string> parts, output;
        std::vector<unsigned> order;
        int rank;
        bool inflected;
    };
    using Table=std::array<std::vector<Row>,257>;
    std::shared_ptr<const Table> published;
    static bool Digit(char c){return c>='0'&&c<='9';}
    static bool Number(const std::string& s){
        if(s.empty()||s.size()>20)return false;
        size_t i=s[0]=='-'||s[0]=='+'?1:0,begin=i;
        while(i<s.size()&&Digit(s[i]))++i;
        if(i==begin||i-begin>12)return false;
        if(i==s.size())return true;
        if(s[i++]!='.')return false;
        begin=i;while(i<s.size()&&Digit(s[i]))++i;
        return i==s.size()&&i>begin&&i-begin<=6;
    }
    static bool Compound(const std::string& s){
        char previous=0;
        for(size_t i=1;i+1<s.size();++i){
            if(Digit(s[i]))continue;
            char c=s[i];
            if(!Digit(s[i-1])||!Digit(s[i+1])){previous=0;continue;}
            if(c==':'||(c=='/'&&previous=='/')||((c=='.'||c=='-')&&(previous=='.'||previous=='-')))return true;
            previous=c;
        }
        return false;
    }
    static bool Match(const Row& r,const std::string& source,std::string& result){
        const auto& first=r.parts.front();
        if(r.owner==source||source.compare(0,first.size(),first)!=0)return false;
        std::array<std::string,6> args;
        size_t at=first.size();
        for(size_t i=0;i<r.order.size();++i){
            const auto& sep=r.parts[i+1];
            if(at>=source.size()||source.size()-at<sep.size())return false;
            size_t end=i+1==r.order.size()?source.size()-sep.size():source.find(sep,at);
            if(end==source.npos||end<=at||end-at>20||source.compare(end,sep.size(),sep)!=0)return false;
            args[i]=source.substr(at,end-at);if(!Number(args[i]))return false;
            at=end+sep.size();
        }
        if(at!=source.size())return false;
        result=r.output[0];
        for(size_t i=0;i<r.order.size();++i){result+=args[r.order[i]];result+=r.output[i+1];}
        return true;
    }
public:
    void Clear(){std::atomic_store(&published,std::shared_ptr<const Table>{});}
    template<class Json> void Configure(const Json& rows){
        if(!rows.is_array()||rows.empty()||rows.size()>2048){Clear();return;}
        auto next=std::make_shared<Table>();
        for(const auto& item:rows){
            if(!item.is_array()||item.size()!=5||!item[0].is_string()||!item[1].is_array()||!item[2].is_array()
              ||(item[3]!=0&&item[3]!=1)||(item[4]!=0&&item[4]!=1)){Clear();return;}
            Row r;r.owner=item[0].template get<std::string>();r.rank=item[3]==1;r.inflected=item[4]==1;
            if(item[1].size()<2||item[1].size()>7||item[2].size()!=item[1].size()*2-1){Clear();return;}
            for(auto& v:item[1]){
                if(!v.is_string()){Clear();return;}
                r.parts.push_back(v.template get<std::string>());
            }
            unsigned seen=0;
            for(size_t j=0;j<item[2].size();++j){
                const auto& v=item[2][j];
                if(j%2==0){
                    if(!v.is_string()){Clear();return;}
                    r.output.push_back(v.template get<std::string>());
                }else{
                    if(!v.is_number_integer()||v<0||v>=r.parts.size()-1){Clear();return;}
                    auto pos=v.template get<unsigned>();if(seen&(1U<<pos)){Clear();return;}
                    seen|=1U<<pos;r.order.push_back(pos);
                }
            }
            const auto& prefix=r.parts[0];
            (*next)[prefix.empty()?256:static_cast<unsigned char>(prefix[0])].push_back(std::move(r));
        }
        std::atomic_store(&published,std::shared_ptr<const Table>(std::move(next)));
    }
    std::string Find(const std::string& source)const{
        auto table=std::atomic_load(&published);
        if(!table||source.empty()||source.size()>1920||source.find_first_of("0123456789")==source.npos||Compound(source))return {};
        std::string answer;int rank=-1;bool conflict=false;
        for(unsigned key:{static_cast<unsigned>(static_cast<unsigned char>(source[0])),256u}){
            for(const auto& row:(*table)[key]){
                std::string candidate;
                if(row.rank<rank||!Match(row,source,candidate))continue;
                if(row.inflected)return {};
                if(row.rank>rank){answer=candidate;rank=row.rank;conflict=false;}
                else if(candidate!=answer)conflict=true;
            }
        }
        return conflict||answer==source||answer.size()>24000?std::string{}:answer;
    }
};
}
