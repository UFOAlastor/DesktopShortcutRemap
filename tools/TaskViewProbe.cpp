#include <windows.h>
#include <UIAutomation.h>
#include <wrl/client.h>
using Microsoft::WRL::ComPtr;
#include <iostream>
#include <set>
#include <string>

std::wstring value(BSTR s) {
    std::wstring result = s ? s : L"";
    SysFreeString(s);
    if (result.size() > 90 || result.find_first_not_of(L"abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_.-") != std::wstring::npos)
        return L"<dynamic>";
    return result;
}
std::wstring describe(IUIAutomationElement* e) {
    BSTR cls = nullptr, id = nullptr, name = nullptr;
    CONTROLTYPEID t = 0;
    e->get_CurrentControlType(&t); e->get_CurrentClassName(&cls); e->get_CurrentAutomationId(&id); e->get_CurrentName(&name);
    std::wstring fixture = L"";
    if (name && (wcscmp(name,L"Fixture A")==0 || wcscmp(name,L"Fixture B")==0)) fixture=name;
    SysFreeString(name);
    ComPtr<IUnknown> invoke, sel;
    e->GetCurrentPattern(UIA_InvokePatternId,&invoke); e->GetCurrentPattern(UIA_SelectionItemPatternId,&sel);
    return std::to_wstring(t)+L":"+value(cls)+L":"+value(id)+L":"+fixture+(invoke?L":Invoke":L"")+(sel?L":Select":L"");
}
int wmain() {
    CoInitializeEx(nullptr,COINIT_MULTITHREADED);
    SetProcessDPIAware();
    ComPtr<IUIAutomation> u;
    if (FAILED(CoCreateInstance(CLSID_CUIAutomation8,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&u)))) return 2;
    ComPtr<IUIAutomationTreeWalker> walk; u->get_RawViewWalker(&walk);
    std::set<std::wstring> seen;
    for(int x=5;x<100;x+=10) for(int y=8;y<100;y+=10) {
        POINT p={GetSystemMetrics(SM_CXSCREEN)*x/100, GetSystemMetrics(SM_CYSCREEN)*y/100};
        ComPtr<IUIAutomationElement> e;
        if(FAILED(u->ElementFromPoint(p,&e))) continue;
        std::wstring path;
        for(int i=0;e && i<18;++i) {
            path+=describe(e.Get())+L" < ";
            ComPtr<IUIAutomationElement> parent; walk->GetParentElement(e.Get(),&parent); e=parent;
        }
        if(seen.insert(path).second) std::wcout<<L"UIA3 "<<x<<L","<<y<<L" "<<path<<std::endl;
    }
}
