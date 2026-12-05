import SwiftUI

struct ResolutionPicker: View {
    @Binding var selection: StreamResolution

    var body: some View {
        Picker("Resolución", selection: $selection) {
            ForEach(StreamResolution.allCases) { option in
                Text(option.label).tag(option)
            }
        }
        .fixedSize()
    }
}

struct SpeedTestReadout: View {
    let state: SpeedTestState
    let dismiss: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Label("Test de velocidad LAN", systemImage: "speedometer")
                    .font(.headline)
                Spacer()
                Button(state.isRunning ? "Cancelar prueba" : "Cerrar prueba", action: dismiss)
            }
            switch state {
            case .idle:
                EmptyView()
            case .waitingForVideo:
                ProgressView("Esperando el vídeo de la Xbox…")
                    .controlSize(.small)
            case .measuring(let progress):
                ProgressView(value: progress) {
                    Text("Midiendo el flujo de juego durante 10 segundos…")
                }
            case .result(let result):
                HStack(spacing: 20) {
                    measurement("Bajada media", NetworkReadout.bitRateText(result.average.receivingBitsPerSecond))
                    measurement("Subida media", NetworkReadout.bitRateText(result.average.sendingBitsPerSecond))
                    measurement("Pico de bajada", NetworkReadout.bitRateText(result.peakReceivingBitsPerSecond))
                    measurement("Ping medio", NetworkReadout.latencyText(result.average.latencyMs))
                }
                Text("Muestra de \(result.measuredSeconds.formatted(.number.precision(.fractionLength(0...1)))) s")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                if let estimate = result.estimatedReceivingBitsPerSecond {
                    Text("Capacidad de bajada estimada por WebRTC · \(NetworkReadout.bitRateText(estimate))")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            case .interrupted(let message):
                Text(message).font(.callout)
            }
        }
        .padding(10)
        .background(.quaternary.opacity(0.35), in: RoundedRectangle(cornerRadius: 8))
    }

    private func measurement(_ label: String, _ value: String) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(label)
                .font(.caption)
                .foregroundStyle(.secondary)
            Text(value)
                .font(.headline)
                .monospacedDigit()
        }
    }
}
