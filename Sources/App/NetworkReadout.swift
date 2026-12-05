import SwiftUI

struct NetworkReadout: View {
    let address: String
    var activity = LinkActivity()
    @State private var probe = Probe.inactive

    private enum Probe {
        case inactive
        case checking
        case measured(Double)
        case timedOut
    }

    var body: some View {
        HStack(spacing: 14) {
            metric("Ping", value: pingValue, icon: "waveform.path")
                .help(activity.latencyMs == nil ? "Tiempo de ida y vuelta por ICMP hasta la IP de la Xbox." : "Tiempo de ida y vuelta del enlace WebRTC.")
            metric("Ancho de banda", value: bandwidthValue, icon: "arrow.up.arrow.down")
                .help("Tráfico medido durante la partida. La flecha indica recepción o envío.")
        }
        .task(id: address) {
            guard let target = LANAddress(address.trimmingCharacters(in: .whitespacesAndNewlines)) else {
                probe = .inactive
                return
            }
            probe = .checking
            do { try await Task.sleep(for: .milliseconds(250)) } catch { return }
            while !Task.isCancelled {
                let milliseconds = await PingProbe.measure(target)
                guard !Task.isCancelled else { return }
                probe = milliseconds.map(Probe.measured) ?? .timedOut
                do { try await Task.sleep(for: .seconds(3)) } catch { return }
            }
        }
    }

    private var pingValue: String {
        if let latency = activity.latencyMs { return Self.latencyText(latency) }
        switch probe {
        case .inactive: return "—"
        case .checking: return "Midiendo…"
        case .timedOut: return "Sin respuesta"
        case .measured(let latency): return Self.latencyText(latency)
        }
    }

    private var bandwidthValue: String {
        guard activity.receivingBitsPerSecond != nil || activity.sendingBitsPerSecond != nil else { return "—" }
        return "↓ \(Self.bitRateText(activity.receivingBitsPerSecond))   ↑ \(Self.bitRateText(activity.sendingBitsPerSecond))"
    }

    static func latencyText(_ latency: Double?) -> String {
        guard let latency else { return "—" }
        return "\(latency.formatted(.number.precision(.fractionLength(0...1)))) ms"
    }

    static func bitRateText(_ bits: Double?) -> String {
        guard let bits else { return "—" }
        if bits >= 1_000_000 { return "\((bits / 1_000_000).formatted(.number.precision(.fractionLength(0...1)))) Mb/s" }
        return "\((bits / 1_000).formatted(.number.precision(.fractionLength(0)))) kb/s"
    }

    private func metric(_ label: String, value: String, icon: String) -> some View {
        Label {
            Text(label + " " + value).monospacedDigit()
        } icon: {
            Image(systemName: icon)
        }
        .font(.caption)
        .foregroundStyle(.secondary)
    }
}
