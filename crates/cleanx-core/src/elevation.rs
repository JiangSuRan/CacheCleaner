//! 提权状态检查与以管理员重启。用 windows-sys 直接调 API，不引入额外依赖。

use std::ffi::OsStr;
use std::io;
use std::os::windows::ffi::OsStrExt;

use windows_sys::Win32::Foundation::{CloseHandle, LocalFree, HANDLE, HINSTANCE, INVALID_HANDLE_VALUE};
use windows_sys::Win32::Security::{
    GetTokenInformation, TokenElevation, TokenUser, TOKEN_ELEVATION, TOKEN_QUERY, TOKEN_USER,
};
use windows_sys::Win32::Security::Authorization::ConvertSidToStringSidW;
use windows_sys::Win32::System::Threading::{GetCurrentProcess, OpenProcessToken};
use windows_sys::Win32::UI::Shell::ShellExecuteW;
use windows_sys::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;

/// 当前进程是否以管理员令牌运行。查询失败按未提权处理（宁可保守）。
pub fn is_elevated() -> bool {
    unsafe {
        let mut token: HANDLE = std::ptr::null_mut();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) == 0 {
            return false;
        }
        let mut elevation = TOKEN_ELEVATION { TokenIsElevated: 0 };
        let mut returned: u32 = 0;
        let ok = GetTokenInformation(
            token,
            TokenElevation,
            (&mut elevation as *mut TOKEN_ELEVATION).cast(),
            std::mem::size_of::<TOKEN_ELEVATION>() as u32,
            &mut returned,
        );
        CloseHandle(token);
        ok != 0 && elevation.TokenIsElevated != 0
    }
}

fn to_wide(text: &str) -> Vec<u16> {
    OsStr::new(text).encode_wide().chain(Some(0)).collect()
}

/// 以 null 结尾的宽字符串转成 `String`，最多读 184 个字符（SID 不会这么长，只防指针失控）。
unsafe fn wide_to_string(mut pointer: windows_sys::core::PWSTR) -> Option<String> {
    let mut units = Vec::new();
    while *pointer != 0 && units.len() < 184 {
        units.push(*pointer);
        pointer = pointer.add(1);
    }
    String::from_utf16(&units).ok()
}

/// 当前登录用户的 SID，形如 `S-1-5-21-…`。回收站目录按它区分用户。取不到时返回 `None`。
pub fn current_user_sid() -> Option<String> {
    unsafe {
        let mut token: HANDLE = std::ptr::null_mut();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) == 0 {
            return None;
        }
        // 第一次调用只为问出需要多少字节。
        let mut needed: u32 = 0;
        GetTokenInformation(token, TokenUser, std::ptr::null_mut(), 0, &mut needed);
        if needed == 0 {
            CloseHandle(token);
            return None;
        }
        let mut buffer = vec![0u8; needed as usize];
        let ok = GetTokenInformation(
            token,
            TokenUser,
            buffer.as_mut_ptr().cast(),
            needed,
            &mut needed,
        );
        CloseHandle(token);
        if ok == 0 {
            return None;
        }
        let user = &*(buffer.as_ptr() as *const TOKEN_USER);
        let mut text: windows_sys::core::PWSTR = std::ptr::null_mut();
        if ConvertSidToStringSidW(user.User.Sid, &mut text) == 0 || text.is_null() {
            return None;
        }
        let sid = wide_to_string(text);
        LocalFree(text.cast());
        sid
    }
}

/// 以管理员身份重新启动本程序（ShellExecuteW runas）。用户在 UAC 里取消会返回错误。
pub fn relaunch_elevated() -> io::Result<()> {
    let exe = std::env::current_exe()?;
    let exe_wide = to_wide(&exe.to_string_lossy());
    let verb = to_wide("runas");
    unsafe {
        // 返回值大于 32 表示成功。
        let result: HINSTANCE = ShellExecuteW(
            std::ptr::null_mut(),
            verb.as_ptr(),
            exe_wide.as_ptr(),
            std::ptr::null(),
            std::ptr::null(),
            SW_SHOWNORMAL,
        );
        if result as usize > 32 && result != INVALID_HANDLE_VALUE {
            Ok(())
        } else {
            Err(io::Error::new(
                io::ErrorKind::PermissionDenied,
                "用户取消或系统拒绝了提权请求",
            ))
        }
    }
}
