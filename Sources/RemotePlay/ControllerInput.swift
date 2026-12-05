import GameController

@MainActor
enum ControllerInput {
    static var connected: Bool {
        GCController.controllers().contains { $0.extendedGamepad != nil }
    }

    static func read() -> GamepadFrame {
        guard let gamepad = GCController.controllers().compactMap(\.extendedGamepad).first else {
            return GamepadFrame()
        }

        var frame = GamepadFrame()
        frame.a = gamepad.buttonA.isPressed
        frame.b = gamepad.buttonB.isPressed
        frame.x = gamepad.buttonX.isPressed
        frame.y = gamepad.buttonY.isPressed
        frame.leftShoulder = gamepad.leftShoulder.isPressed
        frame.rightShoulder = gamepad.rightShoulder.isPressed
        frame.leftThumb = gamepad.leftThumbstickButton?.isPressed ?? false
        frame.rightThumb = gamepad.rightThumbstickButton?.isPressed ?? false
        frame.menu = gamepad.buttonMenu.isPressed
        frame.view = gamepad.buttonOptions?.isPressed ?? false
        frame.nexus = gamepad.buttonHome?.isPressed ?? false
        frame.dpadUp = gamepad.dpad.up.isPressed
        frame.dpadDown = gamepad.dpad.down.isPressed
        frame.dpadLeft = gamepad.dpad.left.isPressed
        frame.dpadRight = gamepad.dpad.right.isPressed
        frame.leftX = deadzone(gamepad.leftThumbstick.xAxis.value)
        frame.leftY = deadzone(gamepad.leftThumbstick.yAxis.value)
        frame.rightX = deadzone(gamepad.rightThumbstick.xAxis.value)
        frame.rightY = deadzone(gamepad.rightThumbstick.yAxis.value)
        frame.leftTrigger = gamepad.leftTrigger.value
        frame.rightTrigger = gamepad.rightTrigger.value
        if frame.view && frame.menu {
            frame.view = false
            frame.menu = false
            frame.nexus = true
        }
        return frame
    }

    private static func deadzone(_ value: Float) -> Float {
        abs(value) < 0.10 ? 0 : value
    }
}
