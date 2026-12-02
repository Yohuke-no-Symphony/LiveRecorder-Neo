"""Trusted Windows bootstrap, embedded in the worker and executed with isolated Python."""
import ctypes as c
from ctypes import wintypes as w
from contextlib import ExitStack
import msvcrt
import os
import subprocess
import sys

kernel = c.WinDLL('kernel32', use_last_error=True)
userenv = c.WinDLL('userenv', use_last_error=True)
advapi = c.WinDLL('advapi32', use_last_error=True)
P = c.c_void_p
SIZE = c.c_size_t


def declare(library, name, result, *types):
    function = getattr(library, name)
    function.restype = result
    function.argtypes = types
    return function


def check(result):
    if not result:
        raise c.WinError(c.get_last_error())
    return result


class Startup(c.Structure):
    _fields_ = [('cb', w.DWORD), ('reserved', w.LPWSTR), ('desktop', w.LPWSTR), ('title', w.LPWSTR),
                ('x', w.DWORD), ('y', w.DWORD), ('cx', w.DWORD), ('cy', w.DWORD), ('countX', w.DWORD),
                ('countY', w.DWORD), ('fill', w.DWORD), ('flags', w.DWORD), ('show', w.WORD),
                ('reservedSize', w.WORD), ('reservedPtr', P), ('stdin', w.HANDLE), ('stdout', w.HANDLE), ('stderr', w.HANDLE)]


class StartupEx(c.Structure):
    _fields_ = [('startup', Startup), ('attributes', P)]


class ProcessInfo(c.Structure):
    _fields_ = [('process', w.HANDLE), ('thread', w.HANDLE), ('pid', w.DWORD), ('tid', w.DWORD)]


class Caps(c.Structure):
    _fields_ = [('sid', P), ('capabilities', P), ('count', w.DWORD), ('reserved', w.DWORD)]


class Limits(c.Structure):
    _fields_ = [('processTime', c.c_int64), ('jobTime', c.c_int64), ('flags', w.DWORD), ('minWorkingSet', SIZE),
                ('maxWorkingSet', SIZE), ('activeProcesses', w.DWORD), ('affinity', SIZE),
                ('priorityClass', w.DWORD), ('schedulingClass', w.DWORD)]


class ExtendedLimits(c.Structure):
    _fields_ = [('basic', Limits), ('io', c.c_uint64 * 6), ('processMemory', SIZE), ('jobMemory', SIZE),
                ('peakProcessMemory', SIZE), ('peakJobMemory', SIZE)]


create_profile = declare(userenv, 'CreateAppContainerProfile', c.c_long, w.LPCWSTR, w.LPCWSTR, w.LPCWSTR, P, w.DWORD, c.POINTER(P))
derive_sid = declare(userenv, 'DeriveAppContainerSidFromAppContainerName', c.c_long, w.LPCWSTR, c.POINTER(P))
delete_profile = declare(userenv, 'DeleteAppContainerProfile', c.c_long, w.LPCWSTR)
free_sid = declare(advapi, 'FreeSid', P, P)
to_string = declare(advapi, 'ConvertSidToStringSidW', w.BOOL, P, c.POINTER(w.LPWSTR))
local_free = declare(kernel, 'LocalFree', P, P)
new_job = declare(kernel, 'CreateJobObjectW', w.HANDLE, P, w.LPCWSTR)
configure = declare(kernel, 'SetInformationJobObject', w.BOOL, w.HANDLE, c.c_int, P, w.DWORD)
close = declare(kernel, 'CloseHandle', w.BOOL, w.HANDLE)
init = declare(kernel, 'InitializeProcThreadAttributeList', w.BOOL, P, w.DWORD, w.DWORD, c.POINTER(SIZE))
update = declare(kernel, 'UpdateProcThreadAttribute', w.BOOL, P, w.DWORD, SIZE, P, SIZE, P, P)
release = declare(kernel, 'DeleteProcThreadAttributeList', None, P)
create = declare(kernel, 'CreateProcessW', w.BOOL, w.LPCWSTR, w.LPWSTR, P, P, w.BOOL, w.DWORD, P,
                 w.LPCWSTR, c.POINTER(StartupEx), c.POINTER(ProcessInfo))
wait = declare(kernel, 'WaitForSingleObject', w.DWORD, w.HANDLE, w.DWORD)
exit_code = declare(kernel, 'GetExitCodeProcess', w.BOOL, w.HANDLE, c.POINTER(w.DWORD))


def acl(path, *arguments):
    tool = os.path.join(os.environ['SystemRoot'], 'System32', 'icacls.exe')
    subprocess.run([tool, path, *arguments, '/Q'], check=True, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL)


def roots(directory):
    # Windows venv launchers resolve their base interpreter and standard library from the installation.
    directories = dict.fromkeys([os.path.realpath(sys.base_prefix), os.path.realpath(os.path.dirname(sys.executable))])
    cfg = os.path.join(os.path.dirname(os.path.dirname(sys.executable)), 'pyvenv.cfg')
    if os.path.isfile(cfg):
        directories[os.path.dirname(cfg)] = None
    home = os.path.normcase(os.path.expanduser('~'))
    for path in directories:
        same_drive = os.path.splitdrive(path)[0].casefold() == os.path.splitdrive(directory)[0].casefold()
        contains_workspace = same_drive and os.path.normcase(os.path.commonpath([path, directory])) == os.path.normcase(path)
        if os.path.dirname(path) == path or os.path.normcase(path) == home or contains_workspace:
            raise ValueError('Configure Python in a dedicated installation directory outside the workspace.')
    return [(path, 'RX') for path in directories] + [(directory, 'M')]


def execute(sid, directory, script):
    with ExitStack() as cleanup:
        job = check(new_job(None, None))
        cleanup.callback(close, job)
        limits = ExtendedLimits()
        limits.basic.flags = 0x2000 | 0x8  # Kill on job close, bound the number of processes.
        limits.basic.activeProcesses = 16
        check(configure(job, 9, c.byref(limits), c.sizeof(limits)))
        size = SIZE()
        init(None, 4, 0, c.byref(size))
        if not size.value:
            raise c.WinError(c.get_last_error())
        attributes = c.create_string_buffer(size.value)
        check(init(attributes, 4, 0, c.byref(size)))
        cleanup.callback(release, attributes)
        caps = Caps(sid, None, 0, 0)
        lpac = w.DWORD(1)
        handles = (w.HANDLE * 3)(*(msvcrt.get_osfhandle(fd) for fd in (0, 1, 2)))
        for handle in handles:
            os.set_handle_inheritable(handle, True)
        job_list = (w.HANDLE * 1)(job)
        for key, value in [(0x20009, caps), (0x2000F, lpac), (0x20002, handles), (0x2000D, job_list)]:
            check(update(attributes, 0, key, c.byref(value), c.sizeof(value), None, None))
        startup = StartupEx()
        startup.startup.cb = c.sizeof(startup)
        startup.startup.flags = 0x100
        startup.startup.stdin, startup.startup.stdout, startup.startup.stderr = handles
        startup.attributes = c.cast(attributes, P)
        process = ProcessInfo()
        environment = {'SystemRoot': os.environ['SystemRoot'], 'HOME': directory, 'TEMP': directory,
                       'TMP': directory, 'MPLCONFIGDIR': os.path.join(directory, '.matplotlib'), 'MPLBACKEND': 'Agg'}
        block = c.create_unicode_buffer('\0'.join(k + '=' + v for k, v in sorted(environment.items())) + '\0\0')
        cmd = c.create_unicode_buffer(subprocess.list2cmdline([sys.executable, '-I', '-B', '-X', 'utf8', script]))
        check(create(sys.executable, cmd, None, None, True, 0x08080400, block, directory, c.byref(startup), c.byref(process)))
        cleanup.callback(close, process.process)
        close(process.thread)
        if wait(process.process, 110000) != 0:
            raise TimeoutError('Python execution timed out.')
        code = w.DWORD()
        check(exit_code(process.process, c.byref(code)))
        return code.value


def main():
    directory, script, profile, mode = sys.argv[1:]
    sid = P()
    if mode == 'clean':
        status = derive_sid(profile, c.byref(sid))
    else:
        status = create_profile(profile, profile, 'Live Recorder isolated analysis', None, 0, c.byref(sid))
    if status < 0:
        raise OSError('AppContainer profile setup failed: 0x%08x' % (status & 0xffffffff))
    with ExitStack() as cleanup:
        cleanup.callback(free_sid, sid)
        value = w.LPWSTR()
        check(to_string(sid, c.byref(value)))
        trustee = '*' + value.value
        local_free(value)
        access = roots(directory)
        if mode == 'clean':
            for path, _ in access:
                acl(path, '/remove:g', trustee)
            delete_profile(profile)
            return 0
        cleanup.callback(delete_profile, profile)
        for path, rights in access:
            acl(path, '/grant:r', trustee + ':(OI)(CI)(' + rights + ')')
            cleanup.callback(acl, path, '/remove:g', trustee)
        return execute(sid, directory, script)


if __name__ == '__main__':
    try:
        sys.exit(main())
    except Exception as error:
        sys.stderr.write('Windows AppContainer isolation failed: ' + str(error) + '\n')
        sys.exit(1)
