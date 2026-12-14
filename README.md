# SimpleOverlay

> Lightweight, click-through Windows performance overlay built with **.NET 8 WPF** — zero DLL injection, anti-cheat friendly, with per-core Hybrid CPU telemetry (P-Core / E-Core), live frametime graph, and customizable themes.

โปรแกรม **Performance Overlay** น้ำหนักเบาแบบโปร่งใส คลิกทะลุได้ 100% สำหรับ Windows (พัฒนาด้วย .NET 8 WPF) ไม่ Inject DLL ลงตัวเกม ปลอดภัยจากระบบ Anti-Cheat พร้อมแยกแสดงการทำงาน CPU รายคอร์อัตโนมัติ (รองรับทั้ง Intel Hybrid P-Core/E-Core และ AMD Ryzen)

---

## ✨ ฟีเจอร์หลัก (v1.1.0)

* **ไอคอน Master Ball (Emerald × Witchbrook 3D Pixel Art):** ฝังเป็นไอคอนแอป `.exe` / System Tray และวางอยู่หน้ารุ่น CPU บน Overlay (นิ่งเวลาปกติ ไม่กวนสายตา และเล่นอนิเมชันหมุน → เปิดฝา → ดาว 5 แฉก ★ → เด้ง 3 ที 1 รอบเฉพาะจังหวะกด `F8 / F9 / F10` หรือเปลี่ยนธีม)
* **ระบบอัปเดตอัตโนมัติ (GitHub Releases Auto-Updater):** ตรวจหาเวอร์ชันใหม่จาก `kunavut40/SimpleOverlay` อัตโนมัติ พร้อมปุ่ม **"เช็กอัปเดต"** และ **"อัปเดตเลย"** ในหน้าตั้งค่า `F8` (ดาวน์โหลด แทนที่ไฟล์ โดยเก็บการตั้งค่าเดิมไว้ครบ และรีสตาร์ทเอง)

* **FPS & Frametime (Windows ETW):** วัด `FPS`, `Frame Time (ms)`, `Avg ms`, `1% Low`, `0.1% Low`, `Latency`, สถานะ `GPU-bound / CPU-bound` และกราฟ Frametime แบบเรียลไทม์ผ่าน Windows ETW (`Microsoft-Windows-DXGI` / `DxgKrnl`) โดยไม่ยุ่งกับไฟล์เกม
* **CPU รายคอร์อัตโนมัติ (Hybrid-Ready):**
  * ตรวจจับโครงสร้างคอร์ผ่าน `GetLogicalProcessorInformationEx` แยก **P-Cores (2 Threads/Core)** และ **E-Cores (1 Thread/Core)** อัตโนมัติ (เช่น Intel Core i7-14700K) และแสดงแยกคอร์บน CPU ทั่วไป
  * แสดง Total Load, Clock (`MHz/GHz`), Package Temp (`°C`) และ Package Power (`W`)
* **GPU, RAM, VRAM & Disk:** แสดง GPU Load, Clock, Temp, Power, Fan %, RAM, VRAM และ Disk Read (`MB/s`)
* **ธีมสี 6 แบบ + ปรับแต่งสดได้ทันที:**
  * ดำ (`Black`), เทา (`Gray`), ขาว (`White`), น้ำเงินเข้ม (`Midnight`), ม่วงไซเบอร์ (`Cyber`), เขียวเข้ม (`Emerald`)
  * ปรับความโปร่งใส (`25%–100%`), สเกล (`70%–140%`), ความโค้งมุม (`0 / 4 / 10 px`), เลือกซ่อน/แสดงโมดูลได้อิสระ
* **ชิดขอบจอ (Fit Edge 0 px) & ลากย้ายอิสระ:** วางชิดขอบหน้าจอพอดี พร้อมแม่เหล็กดูดชิดขอบจอเวลาลาก และขยับละเอียดทีละ 1px ด้วยปุ่มลูกศร
* **Thermal Alert & Polling Rate:** เปลี่ยนสีเตือนความร้อนอัตโนมัติ (`≥75°C` ส้ม · `≥85°C` แดง), ปรับความถี่อัปเดต (`250 / 500 / 1000 ms`), และตั้งเปิดพร้อม Windows ได้

---

## ⌨️ ปุ่มลัด (Global Hotkeys)

| ปุ่มลัด | หน้าที่ |
| :---: | :--- |
| **`F8`** | เปิด / ปิดหน้าต่างตั้งค่า (**Settings**) |
| **`F9`** | **แสดง / ซ่อน** Overlay |
| **`F10`** | **ปลดล็อก / ล็อกโหมดลากย้ายตำแหน่ง** (ใช้เมาส์ลาก หรือกด `↑ ↓ ← →` ขยับทีละ 1px / `Shift + ลูกศร` ทีละ 10px) |

---

## 📥 วิธีดาวน์โหลดและใช้งาน (สำหรับผู้ใช้ทั่วไป)

1. ไปที่แท็บ **[Releases](../../releases/latest)** แล้วดาวน์โหลดไฟล์ `SimpleOverlay-v1.1.0-win-x64.zip`
2. แตกไฟล์ `.zip` ลงในโฟลเดอร์ที่ต้องการ
3. ต้องมี **[.NET 8.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)** บนเครื่อง Windows 10/11
4. เปิดใช้งาน:
   * **แนะนำ (อ่านค่า FPS + CPU Temp/Power ครบ):** ดับเบิลคลิก **`Run-SimpleOverlay-Admin.bat`**
   * **โหมดปกติ (ไม่ขอสิทธิ์ Admin):** ดับเบิลคลิก **`Run-SimpleOverlay.bat`** (หรือ `SimpleOverlay.exe`)
5. กด **`F8`** เพื่อตั้งค่าธีมสี/ขนาด, **`F9`** เพื่อเปิด/ปิด, **`F10`** เพื่อลากย้ายตำแหน่ง (คลิกขวาที่ไอคอนตรงมุมขวาล่าง System Tray เพื่อปิดโปรแกรม)

---

## 🛠️ วิธี Build จาก Source Code

ต้องติดตั้ง **.NET 8.0 SDK (Windows x64)** แล้วรันคำสั่ง:

```powershell
dotnet build SimpleOverlay.csproj -c Release -o Release
```

---

## 🗺️ Roadmap
- [x] เปลี่ยนชื่อ Assembly/Executable เต็มรูปแบบเป็น `SimpleOverlay.exe`
- [x] ไอคอนพิกเซล Master Ball (64×64 Emerald × Witchbrook 3D) เป็นไอคอนแอป + หน้ารุ่น CPU พร้อมอนิเมชันเฉพาะจังหวะกดใช้งาน
- [x] ระบบตรวจจับและอัปเดตอัตโนมัติ (Auto-Updater ผ่าน GitHub Releases)
- [ ] ตัวเลือกสลับไอคอน 9 ตัวละครเพิ่มเติมในหน้าตั้งค่า
