import SwiftUI

@main
struct XboxRemoteLANApp: App {
    @StateObject private var model = ConnectionModel()

    var body: some Scene {
        Window("Xbox Remote LAN", id: "main") {
            ZStack {
                if let session = model.session {
                    PlayView(session: session, returnToConsoles: model.returnToConsoles)
                } else {
                    ConnectionView(model: model)
                }
            }
            .frame(minWidth: 760, minHeight: 500)
            .preferredColorScheme(.dark)
            .tint(Color(red: 0.72, green: 0.92, blue: 0.55))
            .onDisappear { model.returnToConsoles() }
            .task { model.restore() }
        }
        .defaultSize(width: 880, height: 570)
    }
}
