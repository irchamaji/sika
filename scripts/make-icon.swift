// Draws the Sika app icon and writes every icon file both apps use:
//   assets/icon/Sika-1024.png             macOS master (icon grid: 824 px body inside a 1024 canvas)
//   assets/icon/Sika.icns                 macOS app icon (copied into the bundle by build-app.sh)
//   windows/src/Sika.App/Assets/Sika.png  Windows 256 px icon (body almost fills the canvas)
//   windows/src/Sika.App/Assets/Sika.ico  Windows icon, 16–256 px
// Run on the Mac from the repo root: swift scripts/make-icon.swift (only needed when the design changes;
// the generated files are committed).
import AppKit

let root = URL(fileURLWithPath: CommandLine.arguments.count > 1 ? CommandLine.arguments[1] : ".")

// Design space: a 256 px canvas with the body at (7, 7, 242, 242), y pointing down.
let designBody = CGRect(x: 7, y: 7, width: 242, height: 242)

/// Squircle (superellipse, n = 5), close to the macOS app icon shape.
func squircle(in r: CGRect) -> CGPath {
    let path = CGMutablePath()
    let n = 5.0, steps = 720
    for i in 0..<steps {
        let t = Double(i) / Double(steps) * 2 * .pi
        let c = cos(t), s = sin(t)
        let x = pow(abs(c), 2 / n) * (c < 0 ? -1 : 1)
        let y = pow(abs(s), 2 / n) * (s < 0 ? -1 : 1)
        let p = CGPoint(x: r.midX + x * r.width / 2, y: r.midY + y * r.height / 2)
        i == 0 ? path.move(to: p) : path.addLine(to: p)
    }
    path.closeSubpath()
    return path
}

/// White eighth note, in design-space coordinates.
func note() -> CGPath {
    let path = CGMutablePath()
    // Head: tilted ellipse.
    let t = CGAffineTransform(translationX: 110, y: 171).rotated(by: -22 * .pi / 180)
    path.addEllipse(in: CGRect(x: -35, y: -24, width: 70, height: 48), transform: t)
    // Stem, ending inside the head.
    path.addRect(CGRect(x: 127, y: 62, width: 15, height: 100))
    // Flag: leaves the top of the stem, swings out and down.
    let flag = CGMutablePath()
    flag.move(to: CGPoint(x: 141, y: 62))
    flag.addCurve(to: CGPoint(x: 190, y: 88), control1: CGPoint(x: 160, y: 70), control2: CGPoint(x: 182, y: 76))
    flag.addLine(to: CGPoint(x: 190, y: 114))
    flag.addCurve(to: CGPoint(x: 141, y: 92), control1: CGPoint(x: 178, y: 104), control2: CGPoint(x: 160, y: 96))
    flag.closeSubpath()
    path.addPath(flag)
    return path
}

/// Renders the icon with its body placed at `body` (y down) on a `size` px canvas.
func render(size: Int, body: CGRect) -> NSBitmapImageRep {
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: size, pixelsHigh: size, bitsPerSample: 8,
                               samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                               colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    let ctx = NSGraphicsContext(bitmapImageRep: rep)!.cgContext
    ctx.setShouldAntialias(true)
    ctx.interpolationQuality = .high
    // Flip to y down, then map the design body onto `body`.
    ctx.translateBy(x: 0, y: CGFloat(size))
    ctx.scaleBy(x: 1, y: -1)
    let k = body.width / designBody.width
    ctx.translateBy(x: body.minX - designBody.minX * k, y: body.minY - designBody.minY * k)
    ctx.scaleBy(x: k, y: k)

    let shape = squircle(in: designBody)
    ctx.saveGState()
    ctx.addPath(shape)
    ctx.clip()
    let space = CGColorSpace(name: CGColorSpace.sRGB)!
    let colors = [CGColor(srgbRed: 106 / 255, green: 64 / 255, blue: 208 / 255, alpha: 1),
                  CGColor(srgbRed: 168 / 255, green: 67 / 255, blue: 172 / 255, alpha: 1),
                  CGColor(srgbRed: 232 / 255, green: 73 / 255, blue: 138 / 255, alpha: 1)] as CFArray
    let gradient = CGGradient(colorsSpace: space, colors: colors, locations: [0, 0.5, 1])!
    ctx.drawLinearGradient(gradient, start: CGPoint(x: designBody.minX + 40, y: designBody.minY),
                           end: CGPoint(x: designBody.maxX - 40, y: designBody.maxY),
                           options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])
    ctx.restoreGState()

    // Soft shadow under the note so it lifts off the gradient a little.
    ctx.setShadow(offset: CGSize(width: 0, height: 2), blur: 6,
                  color: CGColor(srgbRed: 0.2, green: 0, blue: 0.3, alpha: 0.25))
    ctx.setFillColor(CGColor(gray: 1, alpha: 1))
    ctx.addPath(note())
    ctx.fillPath(using: .winding)
    return rep
}

func write(_ rep: NSBitmapImageRep, to url: URL) throws {
    try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
    try rep.representation(using: .png, properties: [:])!.write(to: url)
}

let iconDir = root.appendingPathComponent("assets/icon")
let iconset = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("Sika.iconset")
try? FileManager.default.removeItem(at: iconset)

// macOS: body is 824/1024 of the canvas, centred (Apple's icon grid).
func macRep(_ size: Int) -> NSBitmapImageRep {
    let s = CGFloat(size), inset = s * 100 / 1024
    return render(size: size, body: CGRect(x: inset, y: inset, width: s - 2 * inset, height: s - 2 * inset))
}
try write(macRep(1024), to: iconDir.appendingPathComponent("Sika-1024.png"))
for base in [16, 32, 128, 256, 512] {
    try write(macRep(base), to: iconset.appendingPathComponent("icon_\(base)x\(base).png"))
    try write(macRep(base * 2), to: iconset.appendingPathComponent("icon_\(base)x\(base)@2x.png"))
}

// Windows: body nearly fills the canvas (same proportions as the design space).
func winRep(_ size: Int) -> NSBitmapImageRep {
    let k = CGFloat(size) / 256
    return render(size: size, body: CGRect(x: designBody.minX * k, y: designBody.minY * k,
                                           width: designBody.width * k, height: designBody.height * k))
}
let winDir = root.appendingPathComponent("windows/src/Sika.App/Assets")
try write(winRep(256), to: winDir.appendingPathComponent("Sika.png"))
// ICO with PNG-encoded entries (supported since Vista).
var entries: [(Int, Data)] = []
for size in [16, 24, 32, 48, 64, 128, 256] {
    entries.append((size, winRep(size).representation(using: .png, properties: [:])!))
}
var ico = Data()
func le16(_ v: Int) { ico.append(contentsOf: [UInt8(v & 0xff), UInt8(v >> 8 & 0xff)]) }
func le32(_ v: Int) { le16(v & 0xffff); le16(v >> 16 & 0xffff) }
le16(0); le16(1); le16(entries.count)
var offset = 6 + 16 * entries.count
for (size, png) in entries {
    ico.append(UInt8(size % 256)); ico.append(UInt8(size % 256)); ico.append(0); ico.append(0)
    le16(1); le16(32); le32(png.count); le32(offset)
    offset += png.count
}
for (_, png) in entries { ico.append(png) }
try ico.write(to: winDir.appendingPathComponent("Sika.ico"))

// macOS .icns from the iconset.
let iconutil = Process()
iconutil.executableURL = URL(fileURLWithPath: "/usr/bin/iconutil")
iconutil.arguments = ["-c", "icns", iconset.path, "-o", iconDir.appendingPathComponent("Sika.icns").path]
try iconutil.run()
iconutil.waitUntilExit()
guard iconutil.terminationStatus == 0 else { fatalError("iconutil failed") }
try? FileManager.default.removeItem(at: iconset)
print("✓ wrote assets/icon/Sika-1024.png, assets/icon/Sika.icns, windows/src/Sika.App/Assets/Sika.png and Sika.ico")
