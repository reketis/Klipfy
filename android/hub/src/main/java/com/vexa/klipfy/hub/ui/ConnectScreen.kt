package com.vexa.klipfy.hub.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.systemBarsPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.rounded.Link
import androidx.compose.material.icons.rounded.LinkOff
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.QrCodeScanner
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning
import com.vexa.klipfy.hub.data.Hub
import com.vexa.klipfy.hub.ui.theme.*
import kotlinx.coroutines.launch

// =====================================================================================
// Conectar ao PC: lendo o QR Code da página Hub do Klipfy, ou digitando o endereço.
// Depois da primeira vez o app lembra do PC e abre direto na biblioteca.
// Também é a tela de "Ajustes" (trocar de PC).
// =====================================================================================

@Composable
fun ConnectScreen() {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val settingsMode = Hub.base != null
    BackHandler(enabled = settingsMode) { Nav.back() }

    var address by remember { mutableStateOf(Hub.base?.removePrefix("http://") ?: "") }
    var code by remember { mutableStateOf("") }
    var needCode by remember { mutableStateOf(false) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }

    fun connect(addr: String) {
        val base = Hub.normalize(addr)
        if (base == null) { error = "Digite o endereço que aparece no Klipfy do PC (ex.: 192.168.0.10:8090)."; return }
        busy = true; error = null
        scope.launch {
            val h = Hub.hello(base, code.trim())
            busy = false
            when {
                h == null -> error = "Não achei o Klipfy em $base. O PC está ligado, com o Hub ligado e no mesmo Wi-Fi?"
                h.needsCode && !h.authorized -> {
                    if (needCode && code.isNotBlank()) error = "Código errado. Confira na página Hub do Klipfy."
                    needCode = true
                }
                else -> {
                    Hub.base = base; Hub.code = code.trim(); Hub.pcName = h.name; Hub.library = null
                    Hub.save()
                    Nav.home()
                    Hub.load()
                }
            }
        }
    }

    fun scan() {
        val options = GmsBarcodeScannerOptions.Builder().setBarcodeFormats(Barcode.FORMAT_QR_CODE).build()
        GmsBarcodeScanning.getClient(context, options).startScan()
            .addOnSuccessListener { b ->
                val raw = b.rawValue ?: return@addOnSuccessListener
                address = raw.removePrefix("http://").trimEnd('/')
                connect(raw)
            }
            .addOnFailureListener { error = "Não consegui abrir o leitor de QR Code. Digite o endereço." }
    }

    Box(Modifier.fillMaxSize().background(Bg).systemBarsPadding().imePadding(), contentAlignment = Alignment.Center) {
        Column(
            Modifier.widthIn(max = 460.dp).fillMaxWidth().verticalScroll(rememberScrollState()).padding(24.dp),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            if (settingsMode) {
                Row(Modifier.fillMaxWidth()) {
                    Row(Modifier.tvClickable(RoundedCornerShape(10.dp)) { Nav.back() }.padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.AutoMirrored.Rounded.ArrowBack, null, tint = TextMain)
                        Spacer(Modifier.size(8.dp))
                        Text("Voltar", color = TextMain, fontWeight = FontWeight.SemiBold)
                    }
                }
                Spacer(Modifier.height(10.dp))
            }

            Box(Modifier.size(72.dp).clip(RoundedCornerShape(20.dp)).background(Accent), contentAlignment = Alignment.Center) {
                Icon(Icons.Rounded.PlayArrow, null, tint = Color.White, modifier = Modifier.size(44.dp))
            }
            Spacer(Modifier.height(16.dp))
            Text(if (settingsMode) "Seu PC" else "Klipfy Hub", fontSize = 26.sp, fontWeight = FontWeight.Bold, color = TextMain)
            Text(
                if (settingsMode) "Conectado a ${Hub.pcName.ifEmpty { "PC" }} (${Hub.base?.removePrefix("http://")})"
                else "Assista à Biblioteca do seu PC aqui. No Klipfy do PC, abra a página Hub e clique em Ligar.",
                color = Muted, textAlign = TextAlign.Center, modifier = Modifier.padding(top = 6.dp, bottom = 26.dp)
            )

            // Ler QR Code (o jeito mais fácil)
            Row(
                Modifier.fillMaxWidth().tvClickable(RoundedCornerShape(14.dp)) { scan() }.background(Accent, RoundedCornerShape(14.dp)).padding(16.dp),
                horizontalArrangement = Arrangement.Center, verticalAlignment = Alignment.CenterVertically
            ) {
                Icon(Icons.Rounded.QrCodeScanner, null, tint = Color.White)
                Spacer(Modifier.size(10.dp))
                Text("Ler o QR Code do PC", color = Color.White, fontWeight = FontWeight.Bold, fontSize = 16.sp)
            }

            Text("ou digite o endereço", color = Faint, fontSize = 12.5.sp, modifier = Modifier.padding(vertical = 16.dp))

            val fieldColors = OutlinedTextFieldDefaults.colors(
                focusedBorderColor = AccentLine, unfocusedBorderColor = Line2,
                focusedContainerColor = Panel2, unfocusedContainerColor = Panel2, cursorColor = AccentLine
            )
            OutlinedTextField(
                value = address, onValueChange = { address = it; error = null }, singleLine = true,
                placeholder = { Text("192.168.0.10:8090", color = Faint) },
                leadingIcon = { Icon(Icons.Rounded.Link, null, tint = Faint) },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                shape = RoundedCornerShape(14.dp), colors = fieldColors, modifier = Modifier.fillMaxWidth()
            )
            if (needCode) {
                Spacer(Modifier.height(10.dp))
                OutlinedTextField(
                    value = code, onValueChange = { code = it.filter(Char::isDigit).take(8); error = null }, singleLine = true,
                    label = { Text("Código de acesso (aparece no PC)") },
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword),
                    shape = RoundedCornerShape(14.dp), colors = fieldColors, modifier = Modifier.fillMaxWidth()
                )
            }
            Spacer(Modifier.height(14.dp))
            Box(
                Modifier.fillMaxWidth().tvClickable(RoundedCornerShape(14.dp)) { if (!busy) connect(address) }
                    .background(Panel2, RoundedCornerShape(14.dp)).padding(15.dp),
                contentAlignment = Alignment.Center
            ) {
                if (busy) CircularProgressIndicator(color = AccentLine, strokeWidth = 2.5.dp, modifier = Modifier.size(22.dp))
                else Text(if (needCode) "Entrar" else "Conectar", color = TextMain, fontWeight = FontWeight.SemiBold, fontSize = 15.sp)
            }
            error?.let {
                Text(it, color = Red, fontSize = 13.sp, textAlign = TextAlign.Center, modifier = Modifier.padding(top = 14.dp))
            }

            if (settingsMode) {
                Spacer(Modifier.height(30.dp))
                Row(Modifier.tvClickable(RoundedCornerShape(10.dp)) { Hub.forget(); Nav.home() }.padding(10.dp), verticalAlignment = Alignment.CenterVertically) {
                    Icon(Icons.Rounded.LinkOff, null, tint = Red, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.size(8.dp))
                    Text("Desconectar deste PC", color = Red, fontWeight = FontWeight.SemiBold)
                }
            } else {
                Spacer(Modifier.height(30.dp))
                Text(
                    "O celular e o PC precisam estar no mesmo Wi-Fi. Os vídeos vão direto do PC para cá: nada passa pela internet.",
                    color = Faint, fontSize = 12.sp, textAlign = TextAlign.Center
                )
            }
        }
    }
}
