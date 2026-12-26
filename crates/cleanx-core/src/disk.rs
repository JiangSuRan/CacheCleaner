//! 系统盘容量。用 sysinfo 的磁盘列表按挂载点匹配系统盘。

use std::path::Path;

use cleanx_model::DiskInfo;

use crate::paths::{display_path, system_drive, system_drive_root};

/// 系统盘的容量信息。取不到时返回零值占位。
pub fn system_disk() -> DiskInfo {
    let want = crate::paths::norm_key(&system_drive_root());
    let disks = sysinfo::Disks::new_with_refreshed_list();
    for disk in disks.list() {
        let mount = display_path(disk.mount_point());
        let mount = mount.trim_end_matches(['\\', '/']).to_string();
        if crate::paths::norm_key(Path::new(&mount)) == want {
            return DiskInfo {
                root: format!("{}\\", mount),
                total: disk.total_space(),
                free: disk.available_space(),
            };
        }
    }
    DiskInfo {
        root: format!("{}\\", system_drive()),
        total: 0,
        free: 0,
    }
}
