import AppKit

extension NSPasteboard.PasteboardType {
    static let luminousWallpaper = NSPasteboard.PasteboardType("com.luminous.wallpaper")
}

// Transparent card hit target that keeps click selection and adds native
// drag reordering for the wallpaper grid.
final class CardButton: NSButton, NSDraggingSource {
    var dragKey: (() -> String)?
    var canAcceptDrop: ((NSPasteboard) -> Bool)?
    var performDrop: ((NSPasteboard, Bool) -> Bool)?
    var dropIndicator: ((Bool?) -> Void)?
    private var pressLocation: NSPoint?

    override var isFlipped: Bool { true }

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        registerForDraggedTypes([.luminousWallpaper])
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    override func mouseDown(with event: NSEvent) {
        pressLocation = event.locationInWindow
    }

    override func mouseUp(with event: NSEvent) {
        let wasClick = pressLocation != nil
        pressLocation = nil
        if wasClick { performClick(nil) }
    }

    override func mouseDragged(with event: NSEvent) {
        guard let start = pressLocation, let key = dragKey?() else { return }
        let now = event.locationInWindow
        guard hypot(now.x - start.x, now.y - start.y) >= 4 else { return }
        pressLocation = nil
        let item = NSPasteboardItem()
        item.setString(key, forType: .luminousWallpaper)
        let draggingItem = NSDraggingItem(pasteboardWriter: item)
        let screenPoint = window?.convertPoint(toScreen: now) ?? .zero
        let frame = NSRect(x: screenPoint.x - bounds.width / 2,
                           y: screenPoint.y - bounds.height / 2,
                           width: bounds.width, height: bounds.height)
        draggingItem.setDraggingFrame(frame, contents: snapshotImage())
        beginDraggingSession(with: [draggingItem], event: event, source: self)
    }

    private func snapshotImage() -> NSImage? {
        guard let rep = bitmapImageRepForCachingDisplay(in: bounds) else { return nil }
        cacheDisplay(in: bounds, to: rep)
        let image = NSImage(size: bounds.size)
        image.addRepresentation(rep)
        return image
    }

    func draggingSession(_ session: NSDraggingSession,
                         sourceOperationMaskFor context: NSDraggingContext) -> NSDragOperation {
        return .move
    }

    private func updateDrop(_ sender: NSDraggingInfo) -> NSDragOperation {
        let pasteboard = sender.draggingPasteboard
        guard canAcceptDrop?(pasteboard) == true else {
            dropIndicator?(nil)
            return []
        }
        let local = convert(sender.draggingLocation, from: nil)
        dropIndicator?(local.y > bounds.midY)
        return .move
    }

    override func draggingEntered(_ sender: NSDraggingInfo) -> NSDragOperation {
        return updateDrop(sender)
    }

    override func draggingUpdated(_ sender: NSDraggingInfo) -> NSDragOperation {
        return updateDrop(sender)
    }

    override func draggingExited(_ sender: NSDraggingInfo?) {
        dropIndicator?(nil)
    }

    override func prepareForDragOperation(_ sender: NSDraggingInfo) -> Bool {
        return canAcceptDrop?(sender.draggingPasteboard) ?? false
    }

    override func performDragOperation(_ sender: NSDraggingInfo) -> Bool {
        let local = convert(sender.draggingLocation, from: nil)
        let after = local.y > bounds.midY
        dropIndicator?(nil)
        return performDrop?(sender.draggingPasteboard, after) ?? false
    }

    override func concludeDragOperation(_ sender: NSDraggingInfo?) {
        dropIndicator?(nil)
    }
}
