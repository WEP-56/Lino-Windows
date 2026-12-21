// This launcher only chooses a safe per-user destination. The pinned, embedded
// Velopack Setup owns installation, rollback, shortcuts and uninstallation.
#include <windows.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <shellapi.h>
#include <shlwapi.h>
#include <xmllite.h>
#include <sddl.h>
#include <wrl/client.h>
#include <commctrl.h>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <vector>
#include <string>
#include <array>
#include <optional>
#include <stdexcept>
#include <cwctype>
#include <cstring>
#include "resource.h"
#include "SetupBuild.h"
using Microsoft::WRL::ComPtr;
namespace fs=std::filesystem;
using std::wstring;
static HINSTANCE instance;
static constexpr wchar_t AppId[]=L"LinoBrowser.Windows", AppExe[]=L"LinoBrowser.exe", AppTitle[]=L"Lino Browser (Windows port)", StubExe[]=L"Lino Browser (Windows port).exe";
static constexpr wchar_t RegistryKey[]=L"Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\LinoBrowser.Windows";
static bool chinese=false;
static const wchar_t* T(const wchar_t* en,const wchar_t* zh){return chinese?zh:en;}
struct Failure{wstring text;};
[[noreturn]] static void Fail(const wchar_t* en,const wchar_t* zh){throw Failure{T(en,zh)};}
struct Handle{HANDLE h=INVALID_HANDLE_VALUE;Handle()=default;explicit Handle(HANDLE value):h(value){}~Handle(){if(h&&h!=INVALID_HANDLE_VALUE)CloseHandle(h);}Handle(const Handle&)=delete;Handle&operator=(const Handle&)=delete;Handle(Handle&& other)noexcept:h(other.h){other.h=INVALID_HANDLE_VALUE;}bool valid()const{return h&&h!=INVALID_HANDLE_VALUE;}};
struct Key{HKEY h=nullptr;~Key(){if(h)RegCloseKey(h);}};
static bool Same(const wstring&a,const wstring&b){return CompareStringOrdinal(a.c_str(),-1,b.c_str(),-1,TRUE)==CSTR_EQUAL;}
static bool Under(const wstring&path,const wstring&root){if(Same(path,root))return true;return path.size()>root.size()&&CompareStringOrdinal(path.c_str(),(int)root.size(),root.c_str(),(int)root.size(),TRUE)==CSTR_EQUAL&&(root.back()==L'\\'||path[root.size()]==L'\\');}
static wstring Known(REFKNOWNFOLDERID id){PWSTR value=nullptr;HRESULT hr=SHGetKnownFolderPath(id,KF_FLAG_DEFAULT,nullptr,&value);if(FAILED(hr)||!value)Fail(L"A Windows folder could not be determined.",L"无法确定 Windows 文件夹。");wstring result(value);CoTaskMemFree(value);return result;}
static wstring Join(const wstring&a,const wchar_t*b){return (fs::path(a)/b).wstring();}
static wstring Canonical(const wstring&raw){
    if(raw.size()<4||raw.size()>220||!iswalpha(raw[0])||raw[1]!=L':'||raw[2]!=L'\\'||raw.find_first_of(L"/\"<>|?*")!=wstring::npos||raw.find(L':',2)!=wstring::npos||raw.back()==L'\\')
        Fail(L"Choose an absolute local drive folder, not a drive root or network path.",L"请选择本地磁盘的绝对文件夹路径，不可使用磁盘根目录或网络路径。");
    for(size_t start=3,end;start<raw.size();start=end+1){end=raw.find(L'\\',start);if(end==wstring::npos)end=raw.size();auto part=raw.substr(start,end-start);if(part.empty()||part==L"."||part==L".."||part.back()==L' '||part.back()==L'.')Fail(L"The folder contains an ambiguous path component.",L"文件夹路径包含不明确的部分。");for(wchar_t c:part)if(c<32)Fail(L"Invalid folder name.",L"无效文件夹名称。");}
    wchar_t full[32768];DWORD len=GetFullPathNameW(raw.c_str(),_countof(full),full,nullptr);if(!len||len>=_countof(full))Fail(L"Invalid installation path.",L"无效安装路径。");
    wstring value(full,len);if(value.size()>220||GetDriveTypeW(value.substr(0,3).c_str())!=DRIVE_FIXED)Fail(L"Use a fixed local drive.",L"请选择本地固定磁盘。");wchar_t dos[32768];if(!QueryDosDeviceW(value.substr(0,2).c_str(),dos,_countof(dos))||wstring(dos).rfind(L"\\Device\\HarddiskVolume",0)!=0)Fail(L"Use a physical local drive, not a substituted drive.",L"请选择物理本地磁盘，不可使用映射盘符。");
    // Expand any existing 8.3 aliases before comparing protected directories.
    // A not-yet-created tail is appended only to the actual existing ancestor.
    fs::path ancestor(value);std::vector<fs::path> tail;
    while(GetFileAttributesW(ancestor.c_str())==INVALID_FILE_ATTRIBUTES){DWORD error=GetLastError();if(error!=ERROR_FILE_NOT_FOUND&&error!=ERROR_PATH_NOT_FOUND)Fail(L"Cannot inspect installation path.",L"无法检查安装路径。");auto parent=ancestor.parent_path();if(parent==ancestor||parent.empty())Fail(L"Invalid installation path.",L"无效安装路径。");tail.push_back(ancestor.filename());ancestor=parent;}
    wchar_t expanded[32768];DWORD longLength=GetLongPathNameW(ancestor.c_str(),expanded,_countof(expanded));if(!longLength||longLength>=_countof(expanded))Fail(L"Cannot resolve the local folder name.",L"无法解析本地文件夹名称。");
    fs::path longPath{wstring(expanded,longLength)};for(auto part=tail.rbegin();part!=tail.rend();++part)longPath/=*part;value=longPath.wstring();if(value.size()>220)Fail(L"Installation path is too long.",L"安装路径过长。");return value;
}
static DWORD Attr(const wstring&path){SetLastError(ERROR_SUCCESS);auto a=GetFileAttributesW(path.c_str());if(a==INVALID_FILE_ATTRIBUTES&&GetLastError()!=ERROR_FILE_NOT_FOUND&&GetLastError()!=ERROR_PATH_NOT_FOUND)Fail(L"The folder cannot be safely inspected.",L"无法安全检查文件夹。");return a;}
static void PlainAncestors(const wstring&path){fs::path current(path);while(!current.empty()){auto a=Attr(current.wstring());if(a!=INVALID_FILE_ATTRIBUTES&&((a&FILE_ATTRIBUTE_REPARSE_POINT)||!(a&FILE_ATTRIBUTE_DIRECTORY)))Fail(L"Links, junctions and files are not valid installation destinations.",L"安装路径不可包含链接、联接点或普通文件。");auto parent=current.parent_path();if(parent==current)break;current=parent;}}
static void ProtectFolders(const wstring&path){
    const auto profile=Known(FOLDERID_Profile),local=Known(FOLDERID_LocalAppData),data=Join(local,L"LinoBrowser");
    if(Under(profile,path)||Under(local,path)||Under(data,path)||Under(path,data))Fail(L"The browser-data or user-profile directory is not an installation folder.",L"浏览器数据或用户配置目录不能作为安装文件夹。");
    for(const auto& root: {Known(FOLDERID_Windows),Known(FOLDERID_ProgramFiles),Known(FOLDERID_ProgramFilesX86),Known(FOLDERID_ProgramData)})
        if(Under(path,root)||Under(root,path))Fail(L"Choose a user-writable folder outside protected system locations.",L"请选择系统保护位置之外、当前用户可写的文件夹。");
}
static bool PlainFile(const wstring&path){auto a=Attr(path);return a!=INVALID_FILE_ATTRIBUTES&&!(a&(FILE_ATTRIBUTE_DIRECTORY|FILE_ATTRIBUTE_REPARSE_POINT));}
static bool EmptyDirectory(const wstring&path){auto a=Attr(path);if(a==INVALID_FILE_ATTRIBUTES)return true;WIN32_FIND_DATAW data{};HANDLE find=FindFirstFileW(Join(path,L"*").c_str(),&data);if(find==INVALID_HANDLE_VALUE){if(GetLastError()==ERROR_FILE_NOT_FOUND)return true;Fail(L"Cannot inspect the destination folder.",L"无法检查目标文件夹。");}bool empty=true;do{if(wcscmp(data.cFileName,L".")&&wcscmp(data.cFileName,L"..")){empty=false;break;}}while(FindNextFileW(find,&data));DWORD code=GetLastError();FindClose(find);if(empty&&code!=ERROR_NO_MORE_FILES)Fail(L"Cannot inspect the destination folder.",L"无法检查目标文件夹。");return empty;}
static wstring RegText(HKEY key,const wchar_t*value){DWORD size=0,type=0;LONG rc=RegGetValueW(key,nullptr,value,RRF_RT_REG_SZ,&type,nullptr,&size);if(rc!=ERROR_SUCCESS||size<sizeof(wchar_t)||size>65536)Fail(L"The existing installation registry is incomplete. Uninstall or repair it first.",L"旧安装的注册信息不完整，请先卸载或修复。");std::vector<wchar_t> buf(size/sizeof(wchar_t)+1);rc=RegGetValueW(key,nullptr,value,RRF_RT_REG_SZ,&type,buf.data(),&size);if(rc!=ERROR_SUCCESS)Fail(L"The existing installation registry could not be read.",L"无法读取旧安装信息。");if(size%sizeof(wchar_t)!=0||wcsnlen_s(buf.data(),buf.size())!=size/sizeof(wchar_t)-1)Fail(L"Invalid installation registry value.",L"安装注册信息无效。");return wstring(buf.data());}
static std::array<unsigned,3> Version(const wstring&text){std::array<unsigned,3> parts{};size_t p=0;for(size_t i=0;i<parts.size();i++){size_t start=p;while(p<text.size()&&text[p]>=L'0'&&text[p]<=L'9'){if(parts[i]>99999)Fail(L"Unsupported installed version.",L"不支持的已安装版本。");parts[i]=parts[i]*10+text[p++]-L'0';}if(p==start||(p-start>1&&text[start]==L'0')||(i!=2&&(p>=text.size()||text[p++]!=L'.')))Fail(L"Unsupported installed version.",L"不支持的已安装版本。");}if(p!=text.size())Fail(L"Unsupported installed version.",L"不支持的已安装版本。");return parts;}
struct Manifest{wstring id,version,exe,title;};
static Manifest ReadManifest(const wstring&path){
    if(!PlainFile(path))Fail(L"The existing folder is not a verified Lino installation.",L"该文件夹不是可确认的 Lino 安装。");
    ComPtr<IStream> stream;HRESULT hr=SHCreateStreamOnFileEx(path.c_str(),STGM_READ|STGM_SHARE_DENY_WRITE,FILE_ATTRIBUTE_NORMAL,FALSE,nullptr,stream.GetAddressOf());if(FAILED(hr))Fail(L"Cannot read the existing installer manifest.",L"无法读取旧安装清单。");
    STATSTG info{};if(FAILED(stream->Stat(&info,STATFLAG_NONAME))||info.cbSize.QuadPart>1024*1024)Fail(L"Invalid installer manifest.",L"无效安装清单。");
    ComPtr<IXmlReader> reader;if(FAILED(CreateXmlReader(__uuidof(IXmlReader),reinterpret_cast<void**>(reader.GetAddressOf()),nullptr))||FAILED(reader->SetProperty(XmlReaderProperty_DtdProcessing,DtdProcessing_Prohibit))||FAILED(reader->SetInput(stream.Get())))Fail(L"Cannot parse the existing installer manifest.",L"无法解析旧安装清单。");
    Manifest result{};XmlNodeType node{};HRESULT read;
    while((read=reader->Read(&node))==S_OK){UINT depth=0;const wchar_t*name=nullptr;if(node!=XmlNodeType_Element||FAILED(reader->GetDepth(&depth))||depth!=2||FAILED(reader->GetLocalName(&name,nullptr)))continue;wstring*target=nullptr;if(!wcscmp(name,L"id"))target=&result.id;else if(!wcscmp(name,L"version"))target=&result.version;else if(!wcscmp(name,L"mainExe"))target=&result.exe;else if(!wcscmp(name,L"title"))target=&result.title;if(!target)continue;if(!target->empty()||reader->IsEmptyElement()||reader->Read(&node)!=S_OK||node!=XmlNodeType_Text)Fail(L"Invalid installer manifest metadata.",L"安装清单元数据无效。");const wchar_t*value=nullptr;UINT length=0;if(FAILED(reader->GetValue(&value,&length))||length==0||length>256)Fail(L"Invalid installer manifest value.",L"安装清单值无效。");target->assign(value,length);if(reader->Read(&node)!=S_OK||node!=XmlNodeType_EndElement)Fail(L"Invalid installer manifest value.",L"安装清单值无效。");}
    if(read!=S_FALSE||!Same(result.id,AppId)||!Same(result.exe,AppExe)||!Same(result.title,AppTitle)||result.version.empty())Fail(L"The existing directory belongs to a different or damaged package.",L"该安装目录属于其他软件包或已损坏。");return result;
}
struct Installed{wstring path,version;};
static void VerifyTree(const wstring&path){
    size_t files=0;
    for(const auto& file:fs::directory_iterator(path)){
        auto name=file.path().filename().wstring();if(!Same(name,L"current")&&!Same(name,L"packages")&&!Same(name,L"Update.exe")&&!Same(name,AppExe)&&!Same(name,StubExe))Fail(L"The existing installation contains unrelated files. Move them elsewhere before upgrading.",L"旧安装目录包含其他文件，请先移出再升级。");
    }
    for(const auto& file:fs::recursive_directory_iterator(path)){
        if(++files>50000)Fail(L"The existing installation contains too many files to inspect safely.",L"旧安装文件过多，无法安全检查。");auto attr=Attr(file.path().wstring());if(attr==INVALID_FILE_ATTRIBUTES||(attr&FILE_ATTRIBUTE_REPARSE_POINT))Fail(L"The existing installation contains a link or junction.",L"旧安装包含链接或联接点。");
    }
}
static std::optional<Installed> ReadInstalled(){
    Key key;LONG rc=RegOpenKeyExW(HKEY_CURRENT_USER,RegistryKey,0,KEY_QUERY_VALUE,&key.h);if(rc==ERROR_FILE_NOT_FOUND)return {};if(rc!=ERROR_SUCCESS)Fail(L"Cannot inspect existing per-user installation.",L"无法检查旧的当前用户安装。");
    Installed app{Canonical(RegText(key.h,L"InstallLocation")),RegText(key.h,L"DisplayVersion")};ProtectFolders(app.path);PlainAncestors(app.path);Version(app.version);
    if(!PlainFile(Join(app.path,L"Update.exe"))||!PlainFile(Join(app.path,L"current\\LinoBrowser.exe")))Fail(L"The registered Lino installation is missing or damaged. Uninstall or repair it first.",L"已登记的 Lino 安装缺失或损坏，请先卸载或修复。");
    PlainAncestors(Join(app.path,L"current"));auto manifest=ReadManifest(Join(app.path,L"current\\sq.version"));if(manifest.version!=app.version)Fail(L"The installed version does not match its registration.",L"旧安装的版本与注册信息不一致。");
    auto command=RegText(key.h,L"UninstallString");int argc=0;LPWSTR*argv=CommandLineToArgvW(command.c_str(),&argc);bool valid=argv&&argc==2&&Same(argv[0],Join(app.path,L"Update.exe"))&&Same(argv[1],L"--uninstall");if(argv)LocalFree(argv);if(!valid)Fail(L"The existing uninstall entry does not match Lino's installed folder.",L"旧安装的卸载入口与其安装目录不一致。");
    VerifyTree(app.path);return app;
}
static wstring Validate(const wstring&raw,const std::optional<Installed>&original){
    auto path=Canonical(raw);ProtectFolders(path);PlainAncestors(path);auto current=ReadInstalled();if(bool(current)!=bool(original)||(current&&(!Same(current->path,original->path)||current->version!=original->version)))Fail(L"The installation changed. Close and reopen Setup.",L"安装状态已发生变化，请重新打开安装程序。");
    if(current){if(!Same(path,current->path))Fail(L"An existing installation must keep its current folder. To move it, uninstall first and reinstall.",L"旧安装必须保留当前目录；如需迁移，请先卸载再安装。");if(Version(current->version)>Version(LINO_SETUP_VERSION))Fail(L"A newer Lino version is already installed. Downgrade is not supported by this installer.",L"已安装更新版本，安装程序不支持降级。");}
    else if(!EmptyDirectory(path))Fail(L"Choose a new or empty dedicated folder. Setup will not overwrite unrelated files.",L"请选择新建或空的专用目录，安装程序不会覆盖无关文件。");return path;
}
static wstring Text(HWND dialog,int id){auto count=GetWindowTextLengthW(GetDlgItem(dialog,id));if(count>220)Fail(L"Installation path is too long.",L"安装路径过长。");std::vector<wchar_t>buf(count+1);GetDlgItemTextW(dialog,id,buf.data(),(int)buf.size());return wstring(buf.data());}
struct UiState{wstring path;std::optional<Installed> installed;};
static void Report(HWND owner,const wstring&message){MessageBoxW(owner,message.c_str(),L"Lino Setup",MB_OK|MB_ICONWARNING);}
static void Browse(HWND hwnd,UiState&state){
    ComPtr<IFileDialog>picker;if(FAILED(CoCreateInstance(CLSID_FileOpenDialog,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(picker.GetAddressOf()))))Fail(L"Cannot open the Windows folder picker.",L"无法打开 Windows 文件夹选择器。");DWORD flags=0;picker->GetOptions(&flags);picker->SetOptions(flags|FOS_PICKFOLDERS|FOS_FORCEFILESYSTEM|FOS_PATHMUSTEXIST|FOS_NOCHANGEDIR|FOS_DONTADDTORECENT);picker->SetTitle(T(L"Choose a parent folder for Lino Browser",L"选择 Lino 浏览器的上级文件夹"));
    try{auto parent=fs::path(Text(hwnd,IDC_PATH)).parent_path().wstring();ComPtr<IShellItem> initial;if(SUCCEEDED(SHCreateItemFromParsingName(parent.c_str(),nullptr,IID_PPV_ARGS(initial.GetAddressOf()))))picker->SetFolder(initial.Get());}catch(...){}
    HRESULT hr=picker->Show(hwnd);if(hr==HRESULT_FROM_WIN32(ERROR_CANCELLED))return;if(FAILED(hr))Fail(L"The folder could not be selected.",L"无法选择文件夹。");ComPtr<IShellItem> result;if(FAILED(picker->GetResult(result.GetAddressOf())))Fail(L"The folder could not be selected.",L"无法选择文件夹。");PWSTR value=nullptr;if(FAILED(result->GetDisplayName(SIGDN_FILESYSPATH,&value)))Fail(L"Choose a local filesystem folder.",L"请选择本地文件系统目录。");wstring path=Join(value,AppId);CoTaskMemFree(value);state.path=path;SetDlgItemTextW(hwnd,IDC_PATH,path.c_str());
}
static INT_PTR CALLBACK Dialog(HWND hwnd,UINT message,WPARAM wparam,LPARAM lparam){
    auto*state=reinterpret_cast<UiState*>(GetWindowLongPtrW(hwnd,GWLP_USERDATA));
    try{
        if(message==WM_INITDIALOG){state=reinterpret_cast<UiState*>(lparam);SetWindowLongPtrW(hwnd,GWLP_USERDATA,reinterpret_cast<LONG_PTR>(state));SendMessageW(hwnd,WM_SETICON,ICON_SMALL,reinterpret_cast<LPARAM>(LoadIconW(instance,MAKEINTRESOURCEW(IDI_LINO))));SetWindowTextW(hwnd,T(L"Install Lino Browser",L"安装 Lino 浏览器"));SetDlgItemTextW(hwnd,IDC_PATHLABEL,T(L"Installation folder",L"安装目录"));SetDlgItemTextW(hwnd,IDC_PATH,state->path.c_str());SendDlgItemMessageW(hwnd,IDC_PATH,EM_SETLIMITTEXT,220,0);SetDlgItemTextW(hwnd,IDC_BROWSE,T(L"Browse...",L"浏览…"));SetDlgItemTextW(hwnd,IDCANCEL,T(L"Cancel",L"取消"));
            if(state->installed){SetDlgItemTextW(hwnd,IDC_INTRO,T(L"An existing Lino installation was found. Upgrade or repair it in its current location.",L"已找到现有 Lino 安装。将在原目录中升级或修复。"));SetDlgItemTextW(hwnd,IDC_NOTE,T(L"Close Lino first. Setup replaces program files; keep personal files elsewhere. Browser data stays separate. To move, uninstall first.",L"请先关闭 Lino。安装程序替换程序文件，请勿在此存放个人文件。浏览器数据另存；迁移请先卸载。"));SendDlgItemMessageW(hwnd,IDC_PATH,EM_SETREADONLY,TRUE,0);EnableWindow(GetDlgItem(hwnd,IDC_BROWSE),FALSE);SetDlgItemTextW(hwnd,IDOK,T(L"Continue",L"继续"));}
            else{SetDlgItemTextW(hwnd,IDC_INTRO,T(L"Choose where Lino Browser is installed (current user only).",L"选择 Lino 浏览器的安装位置（仅当前用户）。"));SetDlgItemTextW(hwnd,IDC_NOTE,T(L"Use a new or empty dedicated folder. Browse selects its parent; you can also edit the full path. Browser data stays separate.",L"请选择新建或空的专用目录。浏览可选择上级目录，也可直接编辑完整路径。浏览器数据另存。"));SetDlgItemTextW(hwnd,IDOK,T(L"Install",L"安装"));}return TRUE;}
        if(message==WM_COMMAND&&state){switch(LOWORD(wparam)){case IDC_BROWSE:Browse(hwnd,*state);return TRUE;case IDOK:state->path=Validate(Text(hwnd,IDC_PATH),state->installed);EndDialog(hwnd,IDOK);return TRUE;case IDCANCEL:EndDialog(hwnd,IDCANCEL);return TRUE;}}
        if(message==WM_CLOSE){EndDialog(hwnd,IDCANCEL);return TRUE;}
    }catch(const Failure&error){Report(hwnd,error.text);return TRUE;}catch(...){Report(hwnd,T(L"The installation folder could not be verified.",L"无法验证安装目录。"));return TRUE;}return FALSE;
}
static wstring Quote(const wstring&value){wstring out=L"\"";size_t slash=0;for(wchar_t c:value){if(c==L'\\'){slash++;continue;}if(c==L'\"')out.append(slash*2+1,L'\\');else out.append(slash,L'\\');slash=0;out.push_back(c);}out.append(slash*2,L'\\');out.push_back(L'\"');return out;}
struct TempFiles{wstring dir,payload,log;bool created=false,wrote=false;~TempFiles(){if(wrote)DeleteFileW(payload.c_str());if(created&&!log.empty())DeleteFileW(log.c_str());if(created)RemoveDirectoryW(dir.c_str());}};
static void Extract(TempFiles&files){auto temp=Join(Known(FOLDERID_LocalAppData),L"Temp");PlainAncestors(temp);if(Attr(temp)==INVALID_FILE_ATTRIBUTES)Fail(L"The local temporary folder is unavailable.",L"本地临时文件夹不可用。");GUID guid{};if(FAILED(CoCreateGuid(&guid)))Fail(L"Cannot allocate a private setup directory.",L"无法分配安装临时目录。");wchar_t name[48];StringFromGUID2(guid,name,_countof(name));files.dir=Join(temp,(wstring(L"LinoSetup-")+name).c_str());if(!CreateDirectoryW(files.dir.c_str(),nullptr))Fail(L"Cannot create a setup temporary folder.",L"无法创建安装临时文件夹。");files.created=true;files.payload=Join(files.dir,L"VelopackSetup.exe");files.log=Join(files.dir,L"setup.log");
    HRSRC res=FindResourceW(instance,MAKEINTRESOURCEW(IDR_VELOPACK),RT_RCDATA);HGLOBAL locked=res?LoadResource(instance,res):nullptr;DWORD size=res?SizeofResource(instance,res):0;auto*bytes=locked?static_cast<const BYTE*>(LockResource(locked)):nullptr;if(!bytes||size<128||size>1024u*1024u*1024u||bytes[0]!='M'||bytes[1]!='Z')Fail(L"The embedded installation package is invalid.",L"内嵌安装包无效。");Handle file(CreateFileW(files.payload.c_str(),GENERIC_WRITE,0,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr));if(!file.valid())Fail(L"Cannot extract the installation package.",L"无法提取安装包。");files.wrote=true;DWORD done=0;while(done<size){DWORD written=0,chunk=(size-done>1024*1024)?1024*1024:size-done;if(!WriteFile(file.h,bytes+done,chunk,&written,nullptr)||written!=chunk)Fail(L"Cannot extract the installation package.",L"无法提取安装包。");done+=written;}if(!FlushFileBuffers(file.h))Fail(L"Cannot flush the package.",L"无法写入安装包。");}
static void VerifyEmbedded(HANDLE file){
    HRSRC res=FindResourceW(instance,MAKEINTRESOURCEW(IDR_VELOPACK),RT_RCDATA);HGLOBAL locked=res?LoadResource(instance,res):nullptr;DWORD size=res?SizeofResource(instance,res):0;auto*bytes=locked?static_cast<const BYTE*>(LockResource(locked)):nullptr;
    LARGE_INTEGER actual{};if(!bytes||size<128||!GetFileSizeEx(file,&actual)||actual.QuadPart!=size)Fail(L"Extracted Setup size does not match embedded package.",L"提取的安装程序与内嵌安装包大小不匹配。");
    std::vector<BYTE> chunk(1024*1024);DWORD offset=0;while(offset<size){DWORD count=(size-offset>chunk.size())?static_cast<DWORD>(chunk.size()):size-offset,read=0;if(!ReadFile(file,chunk.data(),count,&read,nullptr)||read!=count||std::memcmp(chunk.data(),bytes+offset,count)!=0)Fail(L"Extracted Setup does not match embedded package.",L"提取的安装程序与内嵌安装包不匹配。");offset+=read;}
}
static bool SuccessLog(const wstring&path){if(!PlainFile(path))return false;std::error_code error;auto size=fs::file_size(path,error);if(error||size>16*1024*1024)return false;std::ifstream file(fs::path(path),std::ios::binary);std::string line;while(std::getline(file,line)){if(!line.empty()&&line.back()=='\r')line.pop_back();if(line.starts_with("[setup:")&&line.ends_with(" [INFO] Installation completed successfully!"))return true;}return false;}
static int Install(const UiState&state,bool silent,const wstring&externalLog){auto path=Validate(state.path,state.installed);TempFiles files;Extract(files);
    // Pin the extracted child against replacement during process creation.
    Handle directoryPin(CreateFileW(files.dir.c_str(),FILE_READ_ATTRIBUTES,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,OPEN_EXISTING,FILE_FLAG_BACKUP_SEMANTICS|FILE_FLAG_OPEN_REPARSE_POINT,nullptr));BY_HANDLE_FILE_INFORMATION directoryInfo{};
    if(!directoryPin.valid()||!GetFileInformationByHandle(directoryPin.h,&directoryInfo)||(directoryInfo.dwFileAttributes&FILE_ATTRIBUTE_REPARSE_POINT)||!(directoryInfo.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY))Fail(L"Cannot verify setup temporary directory.",L"无法验证安装临时目录。");
    Handle pin(CreateFileW(files.payload.c_str(),GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL|FILE_FLAG_OPEN_REPARSE_POINT,nullptr));if(!pin.valid()||!PlainFile(files.payload))Fail(L"Cannot verify extracted Setup.",L"无法验证提取的安装程序。");
    VerifyEmbedded(pin.h);
    // New directories are created only after explicit consent. Revalidate exact
    // destination and registry immediately before child launch. A cooperating
    // per-user setup is serialized by the outer mutex; same-user interference
    // by arbitrary software is not claimed to be prevented.
    if(!state.installed&&Attr(path)==INVALID_FILE_ATTRIBUTES){std::error_code error;fs::create_directories(path,error);if(error)Fail(L"Cannot create destination. Choose a writable folder.",L"无法创建目标目录，请选择可写文件夹。");}
    path=Validate(path,state.installed);PlainAncestors(files.dir);
    wstring args=Quote(files.payload)+L" --installto "+Quote(path)+L" --log "+Quote(files.log);if(silent)args+=L" --silent";STARTUPINFOW startup{sizeof(startup)};PROCESS_INFORMATION pi{};std::vector<wchar_t>cmd(args.begin(),args.end());cmd.push_back(0);
    if(!CreateProcessW(files.payload.c_str(),cmd.data(),nullptr,nullptr,FALSE,0,nullptr,files.dir.c_str(),&startup,&pi))Fail(L"Cannot start the embedded installer.",L"无法启动内嵌安装程序。");Handle proc(pi.hProcess),thread(pi.hThread);if(WaitForSingleObject(proc.h,INFINITE)!=WAIT_OBJECT_0)Fail(L"Installer did not finish normally.",L"安装程序未正常结束。");DWORD exit=1;GetExitCodeProcess(proc.h,&exit);if(!externalLog.empty()&&PlainFile(files.log))CopyFileW(files.log.c_str(),externalLog.c_str(),TRUE);
    if(exit!=0)Fail(L"Velopack installation failed. See its installation message or log.",L"Velopack 安装失败，请查看其安装提示或日志。");if(!SuccessLog(files.log))return ERROR_INSTALL_USEREXIT;
    auto installed=ReadInstalled();if(!installed||!Same(installed->path,path)||installed->version!=LINO_SETUP_VERSION)Fail(L"Setup finished but the installed package could not be verified.",L"安装结束，但无法确认已安装软件包。");return 0;
}
static Handle SetupMutex(){HANDLE raw=nullptr;if(!OpenProcessToken(GetCurrentProcess(),TOKEN_QUERY,&raw))Fail(L"Cannot identify the current Windows user.",L"无法识别当前 Windows 用户。");Handle owned(raw);DWORD n=0;GetTokenInformation(owned.h,TokenUser,nullptr,0,&n);std::vector<BYTE>buffer(n);if(!n||!GetTokenInformation(owned.h,TokenUser,buffer.data(),n,&n))Fail(L"Cannot identify the current Windows user.",L"无法识别当前 Windows 用户。");LPWSTR sid=nullptr;if(!ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER*>(buffer.data())->User.Sid,&sid))Fail(L"Cannot identify the current Windows user.",L"无法识别当前 Windows 用户。");wstring name=L"Global\\LinoBrowser.Windows.PathSetup.";name+=sid;LocalFree(sid);Handle mutex(CreateMutexW(nullptr,FALSE,name.c_str()));if(!mutex.valid()||GetLastError()==ERROR_ALREADY_EXISTS)Fail(L"Another Lino Setup is running for this account.",L"当前账户已有另一个 Lino 安装程序在运行。");return mutex;}
int WINAPI wWinMain(HINSTANCE h,HINSTANCE,PWSTR,int){instance=h;chinese=PRIMARYLANGID(GetUserDefaultUILanguage())==LANG_CHINESE;bool silent=false;HRESULT co=CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);INITCOMMONCONTROLSEX cc{sizeof(cc),ICC_STANDARD_CLASSES};InitCommonControlsEx(&cc);int result=1;int argc=0;LPWSTR*argv=CommandLineToArgvW(GetCommandLineW(),&argc);for(int i=1;i<argc;i++)if(Same(argv[i],L"--silent")||Same(argv[i],L"-s"))silent=true;
    try{
        auto mutex=SetupMutex();wstring requested,externalLog;for(int i=1;i<argc;i++){wstring arg=argv[i];if(Same(arg,L"--silent")||Same(arg,L"-s"))continue;if((Same(arg,L"--installto")||Same(arg,L"-t"))&&i+1<argc&&requested.empty()){requested=argv[++i];continue;}if(Same(arg,L"--log")&&i+1<argc&&externalLog.empty()){externalLog=argv[++i];continue;}Fail(L"Unsupported Setup command line. Use --silent, --installto <folder>, or --log <new file>.",L"不支持的安装参数，可使用 --silent、--installto <目录> 或 --log <新文件>。");}
        if(!externalLog.empty()){externalLog=Canonical(externalLog);PlainAncestors(fs::path(externalLog).parent_path().wstring());if(Attr(externalLog)!=INVALID_FILE_ATTRIBUTES)Fail(L"The log file must be new.",L"日志文件必须是新文件。");}
        auto installed=ReadInstalled();UiState state{installed?installed->path:requested.empty()?Join(Known(FOLDERID_LocalAppData),AppId):requested,installed};if(installed&&!requested.empty()&&!Same(Canonical(requested),installed->path))Fail(L"Lino already has an installation folder. Uninstall it first to move.",L"Lino 已有安装目录，如需迁移请先卸载。");
        INT_PTR chosen=silent?IDOK:DialogBoxParamW(instance,MAKEINTRESOURCEW(IDD_SETUP),nullptr,Dialog,reinterpret_cast<LPARAM>(&state));if(chosen==-1)Fail(L"Could not open the installation window.",L"无法打开安装窗口。");if(chosen==IDOK)result=Install(state,silent,externalLog);else result=ERROR_INSTALL_USEREXIT;
        if(!silent&&result==0)MessageBoxW(nullptr,T(L"Lino Browser was installed successfully.",L"Lino 浏览器安装成功。"),L"Lino Setup",MB_OK|MB_ICONINFORMATION);
    }catch(const Failure&error){if(!silent)Report(nullptr,error.text);else OutputDebugStringW(error.text.c_str());result=1;}catch(...){if(!silent)Report(nullptr,T(L"Setup could not safely complete.",L"安装程序无法安全完成。"));result=1;}
    if(argv)LocalFree(argv);if(SUCCEEDED(co))CoUninitialize();return result;
}
