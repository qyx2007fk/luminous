import AppKit

struct PointLight: Codable, Equatable {
    var x:Double = 0.5
    var y:Double = 0.5
    var tone = 1
    var power = 65
    var reach = 55

    var valid:Bool {
        (0...1).contains(x) && (0...1).contains(y) && (1...4).contains(tone)
        && (0...100).contains(power) && (0...100).contains(reach)
    }
}

extension Scene {
    // A legacy light becomes a stationary source in the middle of the image.
    var sources:[PointLight] {
        get {
            if let points { return points }
            let old = controls
            return old.lamp == 0 ? [] : [PointLight(tone:old.lamp,power:old.glow,reach:old.radius)]
        }
        set { points = newValue }
    }
}

// Points are saved in image space, so different aspect-fill crops retain registration.
final class LightEditor: NSView {
    override var isFlipped:Bool { true }
    override var mouseDownCanMoveWindow:Bool { false }
    var selected = 0
    var sources = [PointLight]()
    var imageRect = CGRect.zero
    var update:(([PointLight])->Void)?
    var dragging = false

    func show(_ scene:Scene, image:CGImage?) {
        sources = scene.sources
        selected = max(0,min(selected,sources.count-1))
        imageRect = bounds
        if let image, !scene.isWeb {
            let size = CGSize(width:image.width,height:image.height)
            let scale = max(bounds.width/size.width,bounds.height/size.height)
            let w = size.width*scale, h = size.height*scale
            imageRect = CGRect(x:bounds.midX-w/2,y:bounds.midY-h/2,width:w,height:h)
        }
        needsDisplay = true
    }

    private func center(_ light:PointLight) -> CGPoint {
        CGPoint(x:imageRect.minX+imageRect.width*light.x,y:imageRect.minY+imageRect.height*light.y)
    }

    override func draw(_ dirtyRect:NSRect) {
        let message = "点击添加光源 · 拖动定位    \(sources.count)/4" as NSString
        let attrs:[NSAttributedString.Key:Any] = [.font:NSFont.systemFont(ofSize:12,weight:.medium),.foregroundColor:NSColor.white]
        NSColor.black.withAlphaComponent(0.58).setFill()
        NSBezierPath(roundedRect:NSRect(x:10,y:10,width:message.size(withAttributes:attrs).width+20,height:25),xRadius:7,yRadius:7).fill()
        message.draw(at:CGPoint(x:20,y:14),withAttributes:attrs)
        for (i,light) in sources.enumerated() {
            let p = center(light)
            let path = NSBezierPath(ovalIn:CGRect(x:p.x-11,y:p.y-11,width:22,height:22))
            NSColor.black.withAlphaComponent(0.72).setFill()
            path.fill()
            (i == selected ? mint : NSColor.white).setStroke()
            path.lineWidth = i == selected ? 3 : 1
            path.stroke()
            ("\(i+1)" as NSString).draw(at:CGPoint(x:p.x-4,y:p.y-8),withAttributes:attrs)
        }
    }

    override func mouseDown(with event:NSEvent) {
        place(convert(event.locationInWindow,from:nil),begin:true)
    }
    override func mouseDragged(with event:NSEvent) {
        if dragging { place(convert(event.locationInWindow,from:nil),begin:false) }
    }
    override func mouseUp(with event:NSEvent) { dragging = false }

    func place(_ p:CGPoint, begin:Bool) {
        if begin {
            dragging = false
            if let index = sources.lastIndex(where:{ hypot(center($0).x-p.x,center($0).y-p.y)<15 }) {
                selected = index
                dragging = true
                update?(sources)
                return
            }
            guard sources.count < 4 else { NSSound.beep(); return }
            selected = sources.count
            sources.append(PointLight())
            dragging = true
        }
        let x = min(bounds.width-11,max(11,p.x)), y = min(bounds.height-11,max(11,p.y))
        sources[selected].x = min(1, max(0, (x-imageRect.minX)/imageRect.width))
        sources[selected].y = min(1, max(0, (y-imageRect.minY)/imageRect.height))
        update?(sources)
    }
}

// A bounded-resolution height field is sampled once per source image.
// Rebuild the light map only when editing a light, never on the animation clock.
final class LightMap {
    let width:Int, height:Int
    let relief:[Float]
    let palette:[[Float]] = [[1,0.71,0.34],[0.30,0.83,1],[0.78,0.41,1],[1,0.97,0.87]]
    init(image:CGImage?, viewport:CGSize) {
        let w = image?.width ?? Int(viewport.width)
        let h = image?.height ?? Int(viewport.height)
        let scale = min(1, (viewport.width <= 520 ? 512.0 : 1024.0)/Double(max(w,h)))
        width = max(1,Int(Double(w)*scale))
        height = max(1,Int(Double(h)*scale))
        var pixels = [UInt8](repeating:128,count:width*height)
        if let image, let context = CGContext(data:&pixels,width:width,height:height,bitsPerComponent:8,
            bytesPerRow:width,space:CGColorSpaceCreateDeviceGray(),bitmapInfo:CGImageAlphaInfo.none.rawValue) {
            context.interpolationQuality = .high
            context.draw(image,in:CGRect(x:0,y:0,width:width,height:height))
        }
        relief = pixels.map { Float($0)/255 }
    }

    func illuminate(_ lights:[PointLight]) -> CGImage? {
        var rgba = [UInt8](repeating:0,count:width*height*4)
        for light in lights where light.power > 0 {
            let cx = Float(light.x)*Float(width), cy = Float(light.y)*Float(height)
            let radius = max(1,Float(min(width,height))*(0.12+Float(light.reach)*0.0078))
            let power = Float(light.power)/100
            let tint = palette[light.tone-1]
            let left = max(0,Int(cx-radius)), right = min(width,Int(cx+radius)+1)
            let top = max(0,Int(cy-radius)), bottom = min(height,Int(cy+radius)+1)
            for y in top..<bottom {
                let dy = (cy-Float(y))/radius
                for x in left..<right {
                    let dx = (cx-Float(x))/radius
                    let d2 = dx*dx + dy*dy
                    if d2 >= 1 { continue }
                    let i = y*width+x
                    let nx = (relief[y*width+max(0,x-1)]-relief[y*width+min(width-1,x+1)])*4
                    let ny = (relief[max(0,y-1)*width+x]-relief[min(height-1,y+1)*width+x])*4
                    let normal = sqrt(1+nx*nx+ny*ny)
                    let length = sqrt(d2+0.0625)
                    let incidence = max(0,(nx*dx+ny*dy+0.25)/(length*normal))
                    let halfZ = 0.25+length
                    let spec = max(0,(nx*dx+ny*dy+halfZ)/(sqrt(d2+halfZ*halfZ)*normal))
                    let falloff = power*(1-d2)*(1-d2)/(1+7*d2)
                    let diffuse = incidence*(0.46+relief[i]*0.86)
                    let shine = pow(spec,22)*0.42+0.88/(1+940*d2)
                    let energy = falloff*(0.23+diffuse+shine)
                    let alpha = min(0.94,energy/(0.62+energy))
                    let hot = min(1,shine*0.85)
                    let offset = i*4
                    for c in 0..<3 {
                        let lit = tint[c]+(1-tint[c])*hot
                        let result = lit*255*alpha+Float(rgba[offset+c])*(1-alpha)
                        rgba[offset+c] = UInt8(clamping:Int(result))
                    }
                    rgba[offset+3] = UInt8(255*alpha+Float(rgba[offset+3])*(1-alpha))
                }
            }
        }
        let provider = CGDataProvider(data:Data(rgba) as CFData)!
        return CGImage(width:width,height:height,bitsPerComponent:8,bitsPerPixel:32,bytesPerRow:width*4,
            space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:CGBitmapInfo(rawValue:CGImageAlphaInfo.premultipliedLast.rawValue),
            provider:provider,decode:nil,shouldInterpolate:true,intent:.defaultIntent)
    }
}
