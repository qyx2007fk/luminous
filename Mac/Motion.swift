import AppKit

let trails = ["关闭","星尘","霓虹","涟漪","花火"]
let lights = ["删除光源","暖阳","冰蓝","紫霞","月白"]
struct Interaction: Codable, Equatable {
    var trail = 0
    var size = 50
    var length = 50
    var depth = 0
    var lamp = 0
    var glow = 60
    var radius = 55
}

func texture(_ name:String, _ size:Int) -> CGImage? {
    loadImage(assets.appendingPathComponent(name+".png"),size)
}

final class CursorLayers {
    let sparks = CALayer()
    private var trailImage:CGImage?
    private var previous:CGPoint?
    private var configuration = Interaction()
    private var pool = [CALayer]()
    private var slot = 0

    func configure(_ settings:Interaction) {
        if settings.trail != configuration.trail {
            trailImage = settings.trail == 0 ? nil : texture("trail\(settings.trail-1)",96)
            sparks.sublayers = nil
            pool.removeAll()
            slot = 0
        }
        configuration = settings
    }

    func move(_ p:CGPoint?, height:CGFloat) {
        defer { previous = p }
        guard let p else { return }
        guard let last = previous, let image = trailImage else { return }
        let size = height * (0.025+CGFloat(configuration.size)*0.0011)
        let distance = hypot(last.x-p.x,last.y-p.y)
        let count = min(5,1+Int(distance/max(1,size*0.29)))
        for step in 1...count {
            let particle:CALayer
            if pool.count < 52 {
                particle = CALayer()
                particle.contents = image
                particle.opacity = 0
                sparks.addSublayer(particle)
                pool.append(particle)
            } else {
                particle = pool[slot]
                slot = (slot+1)%pool.count
            }
            let t = CGFloat(step)/CGFloat(count)
            particle.position = CGPoint(x:last.x+(p.x-last.x)*t,y:last.y+(p.y-last.y)*t)
            particle.bounds = CGRect(x:0,y:0,width:size,height:size)
            let scale = CABasicAnimation(keyPath:"transform.scale")
            let ring = configuration.trail == 3
            scale.fromValue = ring ? 0.1 : 1
            scale.toValue = ring ? 1.7 : 0.05
            let fade = CABasicAnimation(keyPath:"opacity")
            fade.fromValue = 1
            fade.toValue = 0
            let group = CAAnimationGroup()
            group.duration = 0.14+Double(configuration.length)*0.012
            fade.duration = group.duration
            scale.duration = group.duration
            group.animations = [scale,fade]
            if configuration.trail == 4 {
                let explode = CABasicAnimation(keyPath:"transform.translation")
                explode.fromValue = NSValue(point:.zero)
                explode.toValue = NSValue(point:CGPoint(x:.random(in: -size...size),y:.random(in: -size...size)))
                explode.duration = group.duration
                group.animations?.append(explode)
            }
            particle.add(group,forKey:"trail")
        }
    }
}

private func breathe(_ layer:CALayer, key:String, from:Double, to:Double, duration:Double, phase:Double) {
    let loop = CABasicAnimation(keyPath:key)
    loop.fromValue = from
    loop.toValue = to
    loop.duration = duration
    loop.timeOffset = duration*2*phase
    loop.timingFunction = CAMediaTimingFunction(name:.easeInEaseOut)
    loop.autoreverses = true
    loop.repeatCount = .infinity
    layer.add(loop,forKey:key)
}

private let subjects = Dictionary(grouping:catalog("motion").filter { $0.count == 15 }) { String($0[0]) }

// One-way movement fades at the wrap point. Rain rings expand as they fade.
private func pass(_ layer:CALayer, dx:Double, dy:Double, seconds:Double,
                  alpha:Double, phase:Double, ripple:Bool) {
    let movement = CABasicAnimation(keyPath:ripple ? "transform.scale" : "transform.translation")
    if ripple {
        movement.fromValue = 0.12
        movement.toValue = 1
    } else {
        movement.fromValue = NSValue(point:CGPoint(x:-dx,y:-dy))
        movement.toValue = NSValue(point:CGPoint(x:dx,y:dy))
    }
    movement.duration = seconds
    let fade = CAKeyframeAnimation(keyPath:"opacity")
    fade.keyTimes = ripple ? [0,0.12,0.8,1] : [0,0.13,0.87,1]
    fade.values = [0,alpha,ripple ? 0 : alpha,0]
    fade.duration = seconds
    let group = CAAnimationGroup()
    group.animations = [movement,fade]
    group.duration = seconds
    group.timeOffset = seconds*phase
    group.repeatCount = .infinity
    group.timingFunction = CAMediaTimingFunction(name:.linear)
    layer.add(group,forKey:"pass")
}

func animateScene(_ world:CALayer, _ file:String) {
    world.sublayers = nil
    let scale = max(world.bounds.width/1536, world.bounds.height/864)
    for row in subjects[file] ?? [] {
        let numbers = row[2...11].compactMap { Double($0) }
        guard numbers.count == 10, let phase = Double(row[13]), let vertical = Double(row[14]) else { continue }
        let layer = CALayer()
        layer.frame = CGRect(x:world.bounds.midX+(numbers[0]-768)*scale,
                             y:world.bounds.midY+(numbers[1]-432)*scale,
                             width:numbers[2]*scale,height:numbers[3]*scale)
        layer.contents = texture(String(row[1]), world.bounds.width <= 520 ? 900 : 2048)
        world.addSublayer(layer)
        let dx = numbers[4]*scale, dy = numbers[5]*scale
        let seconds = numbers[6], low = numbers[7], high = numbers[8], pulse = numbers[9]
        layer.opacity = Float((low + high) / 2)
        if row[12] != "sway" {
            layer.opacity = 0
            pass(layer,dx:dx,dy:dy,seconds:seconds,alpha:high,phase:phase,ripple:row[12] == "ripple")
            continue
        }
        if pulse > 0 { breathe(layer,key:"opacity",from:low,to:high,duration:pulse,phase:phase) }
        if dx != 0 { breathe(layer,key:"transform.translation.x",from:-dx,to:dx,duration:seconds,phase:phase) }
        if dy != 0 { breathe(layer,key:"transform.translation.y",from:-dy,to:dy,duration:vertical,phase:phase) }
    }
}
