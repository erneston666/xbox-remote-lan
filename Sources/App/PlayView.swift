import SwiftUI

struct PlayView: View {
    @ObservedObject var session: RemoteSession
    let returnToConsoles: () -> Void

    var body: some View {
        VStack(spacing: 0) {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text(session.console.name)
                        .font(.headline)
                        .lineLimit(1)
                    Spacer()
                    if case .playing(let address) = session.state {
                        Label("LAN · \(address)", systemImage: "point.3.connected.trianglepath.dotted")
                            .font(.system(.callout, design: .monospaced))
                            .foregroundStyle(.secondary)
                    }
                    Button("Salir de la sesión", action: returnToConsoles)
                }
                HStack(spacing: 15) {
                    ResolutionPicker(selection: Binding(get: { session.resolution }, set: session.selectResolution))
                        .disabled(!session.isPlaying || session.speedTest.isRunning)
                    if let size = session.receivedSize {
                        Text("Recibida \(size.label)")
                            .font(.caption)
                            .monospacedDigit()
                            .foregroundStyle(.secondary)
                    }
                    Spacer()
                    Button("Test de velocidad", systemImage: "speedometer", action: session.startSpeedTest)
                        .disabled(!session.isPlaying || session.speedTest.isRunning)
                }
                NetworkReadout(address: session.probeAddress, activity: session.activity)
                if session.speedTest != .idle {
                    SpeedTestReadout(state: session.speedTest, dismiss: session.dismissSpeedTest)
                }
            }
            .padding(14)
            .background(Color(white: 0.12))
            ZStack {
                Color.black
                switch session.state {
                case .connecting(let status):
                    ProgressView(status)
                case .playing:
                    if let track = session.video {
                        VideoSurface(track: track)
                            .aspectRatio(16.0 / 9.0, contentMode: .fit)
                            .accessibilityLabel("Juego de Xbox")
                    }
                    videoNotice
                case .ended(let message):
                    VStack(spacing: 15) {
                        Image(systemName: "tv").font(.system(size: 32))
                        Text(message).multilineTextAlignment(.center)
                        Button("Volver a mis consolas", action: returnToConsoles)
                            .buttonStyle(.borderedProminent)
                    }
                    .frame(maxWidth: 420)
                    .padding(25)
                }
            }
        }
        .sheet(item: $session.dialog) { dialog in
            VStack(alignment: .leading, spacing: 16) {
                Text(dialog.title).font(.headline)
                Text(dialog.text)
                HStack {
                    ForEach(Array(dialog.buttons.enumerated()), id: \.offset) { index, label in
                        Button(label) { session.reply(to: dialog, with: index) }
                    }
                    if dialog.buttons.isEmpty {
                        Button("Aceptar") { session.reply(to: dialog, with: 0) }
                    }
                }
            }
            .padding(24)
            .frame(minWidth: 340)
            .interactiveDismissDisabled()
        }
    }

    @ViewBuilder
    private var videoNotice: some View {
        switch session.videoStatus {
        case .playing:
            EmptyView()
        case .waiting:
            ProgressView("Esperando la imagen de la Xbox…")
        case .stalled(let hasVideoPackets):
            VStack(spacing: 12) {
                Text(hasVideoPackets ? "Llegan datos de vídeo, pero aún no hay imagen" : "Esperando vídeo de la Xbox")
                    .font(.headline)
                Button("Recuperar imagen", action: session.retryVideo)
            }
            .padding(20)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 12))
        }
    }
}
