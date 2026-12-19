"""Run the Release test build on a separate Windows desktop without switching desktops."""
import ctypes as c,os,sys
from ctypes import wintypes as w
from pathlib import Path
os.chdir(Path(__file__).resolve().parents[1])
Path('.artifacts/safety').mkdir(parents=True, exist_ok=True)
os.environ['DOTNET_CLI_UI_LANGUAGE']='en-US'
desk='GuiPilotChecks'+str(os.getpid())
u=c.WinDLL('user32',use_last_error=True)
u.CreateDesktopW.restype=w.HANDLE
h=u.CreateDesktopW(desk,None,None,0,0x1ff,None)
if not h:raise c.WinError(c.get_last_error())
class SI(c.Structure):
 _fields_=[('cb',w.DWORD),('reserved',w.LPWSTR),('lpDesktop',w.LPWSTR),('title',w.LPWSTR)]+[('v%d'%i,w.DWORD) for i in range(8)]+[('show',w.WORD),('b',w.WORD),('r',w.LPVOID),('i',w.HANDLE),('o',w.HANDLE),('e',w.HANDLE)]
class PI(c.Structure):
 _fields_=[('p',w.HANDLE),('t',w.HANDLE),('id',w.DWORD),('tid',w.DWORD)]
si=SI();si.cb=c.sizeof(si);si.lpDesktop='winsta0\\'+desk
pi=PI()
k=c.WinDLL('kernel32',use_last_error=True)
os.environ['GUIPILOT_ISOLATED_DESKTOP']='1'
cmd='cmd.exe /d /c dotnet test host\\GuiPilot.Tests --no-build --no-restore -c Release --nologo > .artifacts\\safety\\tests.log 2>&1'
if not k.CreateProcessW(None,c.create_unicode_buffer(cmd),None,None,False,0x08000000,None,None,c.byref(si),c.byref(pi)):raise c.WinError(c.get_last_error())
print('Isolated',desk,pi.id,flush=True)
if k.WaitForSingleObject(w.HANDLE(pi.p),95000):raise RuntimeError('timeout')
status=w.DWORD();k.GetExitCodeProcess(w.HANDLE(pi.p),c.byref(status));print(status.value)
u.CloseDesktop(w.HANDLE(h))
print(Path('.artifacts/safety/tests.log').read_text(encoding='utf8',errors='replace'))
sys.exit(status.value)
