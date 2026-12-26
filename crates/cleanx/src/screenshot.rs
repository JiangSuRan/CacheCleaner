//! 截图保存：把 egui 的 ColorImage 写成 PNG。

use std::path::Path;

use egui::ColorImage;

pub fn save_png(image: &ColorImage, path: &Path) -> std::io::Result<()> {
    let size = image.size; // [w, h]
    let mut buf = Vec::with_capacity(size[0] * size[1] * 4);
    for px in &image.pixels {
        // Color32 内部按 rgba 字节序存储（premultiplied 由 egui 保证输出为直通）。
        buf.extend_from_slice(&px.to_array());
    }
    let img = image::RgbaImage::from_raw(size[0] as u32, size[1] as u32, buf)
        .ok_or_else(|| std::io::Error::new(std::io::ErrorKind::InvalidData, "像素数据长度不符"))?;
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent)?;
    }
    img.save(path)
        .map_err(|err| std::io::Error::new(std::io::ErrorKind::Other, err.to_string()))
}
