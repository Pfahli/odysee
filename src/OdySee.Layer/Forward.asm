; Forwards the rarely used dxgi.dll exports to the system dxgi.dll unchanged (any signature): a jump to the real
; function, resolved on first use. Arguments in rcx/rdx/r8/r9 are parked in the caller's home space meanwhile.
EXTERN g_fwd:QWORD
EXTERN ResolveForwards:PROC

.CODE

FWD MACRO name, idx
    LOCAL resolve, missing
PUBLIC name
name PROC
    mov rax, QWORD PTR [g_fwd + idx*8]
    test rax, rax
    jz resolve
    jmp rax
resolve:
    mov [rsp+8], rcx
    mov [rsp+16], rdx
    mov [rsp+24], r8
    mov [rsp+32], r9
    sub rsp, 28h
    call ResolveForwards
    add rsp, 28h
    mov rcx, [rsp+8]
    mov rdx, [rsp+16]
    mov r8, [rsp+24]
    mov r9, [rsp+32]
    mov rax, QWORD PTR [g_fwd + idx*8]
    test rax, rax
    jz missing
    jmp rax
missing:
    mov eax, 80004005h
    ret
name ENDP
ENDM

FWD ApplyCompatResolutionQuirking, 0
FWD CompatString, 1
FWD CompatValue, 2
FWD DXGID3D10CreateDevice, 3
FWD DXGID3D10CreateLayeredDevice, 4
FWD DXGID3D10GetLayeredDeviceSize, 5
FWD DXGID3D10RegisterLayers, 6
FWD DXGIDeclareAdapterRemovalSupport, 7
FWD DXGIDisableVBlankVirtualization, 8
FWD DXGIDumpJournal, 9
FWD DXGIGetDebugInterface1, 10
FWD DXGIReportAdapterConfiguration, 11
FWD PIXBeginCapture, 12
FWD PIXEndCapture, 13
FWD PIXGetCaptureState, 14
FWD SetAppCompatStringPointer, 15
FWD UpdateHMDEmulationStatus, 16

END
