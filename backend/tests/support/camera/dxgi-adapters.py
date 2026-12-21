"""Enumerate the DXGI adapter indices used by ONNX Runtime DirectML."""
import ctypes as c
from ctypes import wintypes as w
import json
import uuid


class GUID(c.Structure):
    _fields_ = [('data', c.c_ubyte * 16)]


class LUID(c.Structure):
    _fields_ = [('low', w.DWORD), ('high', w.LONG)]


class Description(c.Structure):
    _fields_ = [('name', w.WCHAR * 128), ('vendor', w.UINT), ('device', w.UINT),
                ('subsystem', w.UINT), ('revision', w.UINT),
                ('videoMemory', c.c_size_t), ('systemMemory', c.c_size_t),
                ('sharedMemory', c.c_size_t), ('luid', LUID), ('flags', w.UINT)]


def method(obj, index, result, *arguments):
    table = c.cast(obj, c.POINTER(c.POINTER(c.c_void_p))).contents
    return c.WINFUNCTYPE(result, c.c_void_p, *arguments)(table[index])


def adapters():
    factory = c.c_void_p()
    iid = GUID.from_buffer_copy(uuid.UUID('770aae78-f26f-4dba-a829-253c83d1b387').bytes_le)
    create = c.WinDLL('dxgi').CreateDXGIFactory1
    create.argtypes = [c.POINTER(GUID), c.POINTER(c.c_void_p)]
    create.restype = c.c_long
    status = create(c.byref(iid), c.byref(factory))
    if status < 0:
        raise OSError(f'CreateDXGIFactory1 failed: {status & 0xffffffff:x}')
    result = []
    try:
        for index in range(32):
            adapter = c.c_void_p()
            status = method(factory, 12, c.c_long, w.UINT, c.POINTER(c.c_void_p))(factory, index, c.byref(adapter))
            if status & 0xffffffff == 0x887a0002:
                break
            if status < 0:
                raise OSError(f'EnumAdapters1 failed: {status & 0xffffffff:x}')
            try:
                desc = Description()
                status = method(adapter, 10, c.c_long, c.POINTER(Description))(adapter, c.byref(desc))
                if status < 0:
                    raise OSError('GetDesc1 failed')
                result.append({'deviceId': index, 'name': desc.name,
                               'dedicatedVideoMemoryMiB': desc.videoMemory // 1048576,
                               'software': bool(desc.flags & 2)})
            finally:
                method(adapter, 2, w.ULONG)(adapter)
    finally:
        method(factory, 2, w.ULONG)(factory)
    return result


if __name__ == '__main__':
    print(json.dumps(adapters(), indent=2))
