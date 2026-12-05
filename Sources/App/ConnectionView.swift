import AppKit
import GameController
import SwiftUI

struct ConnectionView: View {
    @ObservedObject var model: ConnectionModel
    @State private var controllerConnected = ControllerInput.connected

    private let background = Color(red: 0.080, green: 0.095, blue: 0.105)
    private let panel = Color(red: 0.121, green: 0.146, blue: 0.151)
    private let accent = Color(red: 0.72, green: 0.92, blue: 0.55)

    var body: some View {
        HStack(spacing: 0) {
            sidebar
            Divider()
            VStack(alignment: .leading, spacing: 22) {
                header
                if let code = model.signInCode {
                    verify(code)
                } else if model.linked {
                    consoles
                } else {
                    signIn
                }
                Spacer(minLength: 0)
                if let message = model.status {
                    Label(message, systemImage: "exclamationmark.circle")
                        .foregroundStyle(.orange)
                        .font(.callout)
                        .fixedSize(horizontal: false, vertical: true)
                        .accessibilityAddTraits(.updatesFrequently)
                }
            }
            .padding(34)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .background(background)
        }
        .onReceive(NotificationCenter.default.publisher(for: .GCControllerDidConnect)) { _ in
            controllerConnected = ControllerInput.connected
        }
        .onReceive(NotificationCenter.default.publisher(for: .GCControllerDidDisconnect)) { _ in
            controllerConnected = ControllerInput.connected
        }
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 20) {
            Image(systemName: "gamecontroller.fill")
                .font(.system(size: 36, weight: .medium))
                .foregroundStyle(accent)
                .accessibilityHidden(true)
            Text("Xbox\nRemote LAN")
                .font(.system(size: 37, weight: .semibold, design: .default))
                .tracking(-1.6)
                .lineSpacing(-1)
                .fixedSize(horizontal: true, vertical: true)
                .accessibilityAddTraits(.isHeader)
            Text("Juega desde tu consola en la red local.")
                .font(.callout)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Spacer()
            Label {
                Text(controllerConnected ? "Mando conectado" : "Sin mando conectado")
            } icon: {
                Image(systemName: "gamecontroller")
                    .foregroundStyle(controllerConnected ? accent : .secondary)
            }
            .font(.callout)
            .foregroundStyle(.secondary)
            if !controllerConnected {
                Text("Empareja tu mando Xbox en los ajustes de Bluetooth del Mac.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(30)
        .frame(width: 258, alignment: .leading)
        .frame(maxHeight: .infinity, alignment: .topLeading)
        .background(panel)
    }

    private var header: some View {
        HStack(alignment: .top) {
            VStack(alignment: .leading, spacing: 8) {
                Text(model.linked ? "Tu consola" : "Vincula tu Xbox")
                    .font(.largeTitle.weight(.semibold))
                    .accessibilityAddTraits(.isHeader)
                Text(model.linked
                     ? "Mantén el Mac y la Xbox en la misma red."
                     : "Usa la cuenta de Microsoft asociada a tu consola.")
                .foregroundStyle(.secondary)
            }
            Spacer(minLength: 8)
            if model.linked {
                Button("Cerrar sesión", action: model.signOut)
                    .buttonStyle(.borderless)
                    .disabled(model.working)
            }
        }
    }

    private var signIn: some View {
        VStack(alignment: .leading, spacing: 14) {
            Button("Iniciar sesión con Microsoft", action: model.signIn)
                .buttonStyle(.borderedProminent)
                .controlSize(.large)
                .disabled(model.working)
            if model.working { ProgressView("Preparando la sesión…").controlSize(.small) }
        }
    }

    private func verify(_ code: MicrosoftAuth.DeviceCode) -> some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Introduce este código en la página de Microsoft.")
                .foregroundStyle(.secondary)
            HStack(spacing: 12) {
                Text(code.user_code)
                    .font(.system(size: 30, weight: .semibold, design: .monospaced))
                    .textSelection(.enabled)
                Button("Copiar código", systemImage: "document.on.document") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(code.user_code, forType: .string)
                }
                .labelStyle(.iconOnly)
                .help("Copiar código")
            }
            HStack(spacing: 14) {
                Button("Abrir Microsoft ↗") {
                    guard let url = URL(string: code.verification_uri), url.scheme == "https",
                          let host = url.host,
                          host == "microsoft.com" || host.hasSuffix(".microsoft.com")
                            || host == "live.com" || host.hasSuffix(".live.com") else { return }
                    NSWorkspace.shared.open(url)
                }
                .buttonStyle(.borderedProminent)
                Button("Cancelar", action: model.cancelSignIn)
            }
            ProgressView("Esperando la confirmación…").controlSize(.small)
        }
    }

    private var consoles: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack {
                if model.consoles.isEmpty {
                    Text(model.working ? "Buscando tu Xbox…" : "No hay consolas vinculadas")
                        .font(.headline)
                } else {
                    Picker("Consola", selection: $model.selection) {
                        ForEach(model.consoles) { console in
                            Text(console.name).tag(Optional(console.id))
                        }
                    }
                    .labelsHidden()
                    .accessibilityLabel("Consola")
                    .frame(maxWidth: .infinity)
                }
                Spacer(minLength: 10)
                Button("Actualizar consolas", systemImage: "arrow.clockwise", action: model.refresh)
                    .labelStyle(.iconOnly)
                    .help("Actualizar consolas")
                    .disabled(model.working)
            }
            if model.consoles.isEmpty && !model.working {
                Text("Activa las funciones remotas en Ajustes → Dispositivos y conexiones en tu Xbox.")
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }
            if model.selectedConsole != nil {
                VStack(alignment: .leading, spacing: 6) {
                    Text("Dirección IP de la Xbox").font(.headline)
                    TextField("Automática · introduce una IP si hace falta", text: $model.address)
                        .textFieldStyle(.roundedBorder)
                        .accessibilityLabel("Dirección IP de la Xbox")
                        .onSubmit(model.connect)
                    Text("Deja el campo vacío para usar la dirección anunciada por la consola.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                NetworkReadout(address: model.address)
                ResolutionPicker(selection: $model.resolution)
                    .disabled(model.working)
                HStack(spacing: 12) {
                    Button("Conectar", systemImage: "play.fill", action: model.connect)
                        .buttonStyle(.borderedProminent)
                    Button("Test de velocidad", systemImage: "speedometer", action: model.runSpeedTest)
                        .help("Abre la sesión y mide 10 segundos de tráfico entre el Mac y la Xbox.")
                }
                .controlSize(.large)
                .disabled(model.working)
                Text("Esta versión usa Internet para abrir la sesión. La partida requiere una ruta directa por LAN.")
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(20)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(panel, in: RoundedRectangle(cornerRadius: 14))
    }
}
