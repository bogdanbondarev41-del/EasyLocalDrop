package com.localdrop.android.ui

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.provider.Settings
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.ArrowBack
import androidx.compose.material.icons.outlined.QrCodeScanner
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalLifecycleOwner
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import com.google.mlkit.vision.barcode.BarcodeScannerOptions
import com.google.mlkit.vision.barcode.BarcodeScanning
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.common.InputImage
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.math.min

@Composable
fun QrScannerScreen(
    onBack: () -> Unit,
    onScanned: (String) -> Unit,
) {
    BackHandler(onBack = onBack)
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    var granted by remember {
        mutableStateOf(
            ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) ==
                PackageManager.PERMISSION_GRANTED,
        )
    }
    val permissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted = it }
    var cameraError by remember { mutableStateOf<String?>(null) }

    LaunchedEffect(Unit) {
        if (!granted) permissionLauncher.launch(Manifest.permission.CAMERA)
    }
    DisposableEffect(lifecycleOwner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                granted = ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) ==
                    PackageManager.PERMISSION_GRANTED
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black),
    ) {
        if (granted) {
            CameraPreview(
                onScanned = onScanned,
                onError = { cameraError = it },
                modifier = Modifier.fillMaxSize(),
            )
            ScannerOverlay(
                onBack = onBack,
                error = cameraError,
                modifier = Modifier.fillMaxSize(),
            )
        } else {
            CameraPermissionPanel(
                onBack = onBack,
                onRequest = { permissionLauncher.launch(Manifest.permission.CAMERA) },
                onOpenSettings = {
                    val intent = Intent(
                        Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                        Uri.parse("package:${context.packageName}"),
                    )
                    runCatching { context.startActivity(intent) }
                },
            )
        }
    }
}

@Composable
private fun CameraPreview(
    onScanned: (String) -> Unit,
    onError: (String) -> Unit,
    modifier: Modifier = Modifier,
) {
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val currentOnScanned by rememberUpdatedState(onScanned)
    val currentOnError by rememberUpdatedState(onError)
    val scanner = remember {
        BarcodeScanning.getClient(
            BarcodeScannerOptions.Builder()
                .setBarcodeFormats(Barcode.FORMAT_QR_CODE)
                .build(),
        )
    }
    val executor = remember { Executors.newSingleThreadExecutor() }
    val mainExecutor = remember(context) { ContextCompat.getMainExecutor(context) }
    val delivered = remember { AtomicBoolean(false) }
    val disposed = remember { AtomicBoolean(false) }
    val providerRef = remember { arrayOfNulls<ProcessCameraProvider>(1) }
    val analysisRef = remember { arrayOfNulls<ImageAnalysis>(1) }

    AndroidView(
        modifier = modifier,
        factory = { ctx ->
            val previewView = PreviewView(ctx).apply {
                implementationMode = PreviewView.ImplementationMode.COMPATIBLE
                scaleType = PreviewView.ScaleType.FILL_CENTER
            }
            val providerFuture = ProcessCameraProvider.getInstance(ctx)
            providerFuture.addListener(
                {
                    if (disposed.get()) return@addListener
                    try {
                        val provider = providerFuture.get()
                        if (disposed.get()) return@addListener
                        providerRef[0] = provider
                        val preview = Preview.Builder().build().also {
                            it.setSurfaceProvider(previewView.surfaceProvider)
                        }
                        val analysis = ImageAnalysis.Builder()
                            .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                            .build()
                        analysis.setAnalyzer(executor) { imageProxy: ImageProxy ->
                            if (disposed.get() || delivered.get()) {
                                imageProxy.close()
                                return@setAnalyzer
                            }
                            val mediaImage = imageProxy.image
                            if (mediaImage == null) {
                                imageProxy.close()
                                return@setAnalyzer
                            }
                            val input = InputImage.fromMediaImage(
                                mediaImage,
                                imageProxy.imageInfo.rotationDegrees,
                            )
                            scanner.process(input)
                                .addOnSuccessListener { barcodes ->
                                    if (delivered.get() || disposed.get()) return@addOnSuccessListener
                                    val raw = barcodes.firstNotNullOfOrNull { it.rawValue }
                                    if (!raw.isNullOrBlank() && delivered.compareAndSet(false, true)) {
                                        mainExecutor.execute {
                                            if (!disposed.get()) currentOnScanned(raw)
                                        }
                                    }
                                }
                                .addOnFailureListener { error ->
                                    mainExecutor.execute {
                                        if (!disposed.get()) {
                                            currentOnError(error.message ?: "Не удалось распознать QR")
                                        }
                                    }
                                }
                                .addOnCompleteListener { imageProxy.close() }
                        }
                        analysisRef[0] = analysis
                        provider.unbindAll()
                        provider.bindToLifecycle(
                            lifecycleOwner,
                            CameraSelector.DEFAULT_BACK_CAMERA,
                            preview,
                            analysis,
                        )
                    } catch (e: Exception) {
                        mainExecutor.execute {
                            if (!disposed.get()) {
                                currentOnError("Не удалось открыть камеру. Попробуй вставить ссылку вручную")
                            }
                        }
                    }
                },
                mainExecutor,
            )
            previewView
        },
    )

    DisposableEffect(Unit) {
        onDispose {
            disposed.set(true)
            runCatching { analysisRef[0]?.clearAnalyzer() }
            runCatching { providerRef[0]?.unbindAll() }
            runCatching { scanner.close() }
            executor.shutdown()
        }
    }
}

@Composable
private fun ScannerOverlay(
    onBack: () -> Unit,
    error: String?,
    modifier: Modifier = Modifier,
) {
    Box(modifier = modifier) {
        Canvas(Modifier.fillMaxSize()) {
            val side = min(size.width, size.height) * 0.68f
            val left = (size.width - side) / 2f
            val top = (size.height - side) / 2f - 24.dp.toPx()
            val cutout = Rect(left, top, left + side, top + side)
            val corner = CornerRadius(20.dp.toPx())
            val scrim = Path().apply {
                fillType = PathFillType.EvenOdd
                addRect(Rect(0f, 0f, size.width, size.height))
                addRoundRect(RoundRect(cutout, corner))
            }
            drawPath(scrim, Color.Black.copy(alpha = 0.58f))
            drawRoundRect(
                color = Color.White.copy(alpha = 0.28f),
                topLeft = cutout.topLeft,
                size = cutout.size,
                cornerRadius = corner,
                style = Stroke(1.dp.toPx()),
            )

            val arm = 28.dp.toPx()
            val stroke = 3.dp.toPx()
            fun cornerLine(x1: Float, y1: Float, x2: Float, y2: Float) {
                drawLine(
                    color = LdAccent,
                    start = Offset(x1, y1),
                    end = Offset(x2, y2),
                    strokeWidth = stroke,
                    cap = StrokeCap.Round,
                )
            }
            cornerLine(cutout.left, cutout.top + arm, cutout.left, cutout.top)
            cornerLine(cutout.left, cutout.top, cutout.left + arm, cutout.top)
            cornerLine(cutout.right - arm, cutout.top, cutout.right, cutout.top)
            cornerLine(cutout.right, cutout.top, cutout.right, cutout.top + arm)
            cornerLine(cutout.left, cutout.bottom - arm, cutout.left, cutout.bottom)
            cornerLine(cutout.left, cutout.bottom, cutout.left + arm, cutout.bottom)
            cornerLine(cutout.right - arm, cutout.bottom, cutout.right, cutout.bottom)
            cornerLine(cutout.right, cutout.bottom - arm, cutout.right, cutout.bottom)
        }

        Row(
            modifier = Modifier
                .fillMaxWidth()
                .statusBarsPadding()
                .padding(horizontal = 12.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            CircleIconButton(
                icon = Icons.Outlined.ArrowBack,
                contentDescription = "Закрыть сканер",
                onClick = onBack,
                background = Color(0xB3000000),
                tint = Color.White,
            )
            Spacer(Modifier.weight(1f))
            Surface(
                shape = RoundedCornerShape(10.dp),
                color = Color(0xB3000000),
            ) {
                Text(
                    "QR-код с ПК",
                    style = MaterialTheme.typography.labelLarge,
                    color = Color.White,
                    modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
                )
            }
        }

        Column(
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .fillMaxWidth()
                .navigationBarsPadding()
                .padding(horizontal = 24.dp, vertical = 24.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Surface(
                shape = RoundedCornerShape(16.dp),
                color = Color(0xCC141311),
                border = androidx.compose.foundation.BorderStroke(1.dp, LdLineStrong),
            ) {
                Column(
                    modifier = Modifier.padding(horizontal = 20.dp, vertical = 16.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    Icon(
                        Icons.Outlined.QrCodeScanner,
                        contentDescription = null,
                        tint = LdAccent,
                        modifier = Modifier.size(24.dp),
                    )
                    Spacer(Modifier.height(8.dp))
                    Text(
                        "Наведи на QR в окне EasyLocalDrop на ПК",
                        style = MaterialTheme.typography.titleSmall,
                        color = Color.White,
                        textAlign = TextAlign.Center,
                    )
                    Spacer(Modifier.height(4.dp))
                    Text(
                        if (error.isNullOrBlank()) {
                            "Ссылка сработает сама — вводить ничего не нужно"
                        } else {
                            error
                        },
                        style = MaterialTheme.typography.bodySmall,
                        color = if (error.isNullOrBlank()) LdTextSecondary else LdDanger,
                        textAlign = TextAlign.Center,
                    )
                }
            }
        }
    }
}

@Composable
private fun CameraPermissionPanel(
    onBack: () -> Unit,
    onRequest: () -> Unit,
    onOpenSettings: () -> Unit,
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(LdBg)
            .windowInsetsPadding(WindowInsets.safeDrawing)
            .padding(horizontal = 24.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center,
    ) {
        BrandMark(48.dp)
        Spacer(Modifier.height(24.dp))
        Text(
            "Нужна камера",
            style = MaterialTheme.typography.headlineMedium,
            color = LdText,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(8.dp))
        Text(
            "Разреши доступ к камере — наведу её на QR в окне EasyLocalDrop на компьютере. Или вернись и вставь IP или ссылку вручную.",
            style = MaterialTheme.typography.bodyLarge,
            color = LdTextSecondary,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(24.dp))
        PrimaryButton(
            text = "Разрешить камеру",
            onClick = onRequest,
            modifier = Modifier.fillMaxWidth(),
        )
        Spacer(Modifier.height(12.dp))
        SecondaryButton(
            text = "Ввести ссылку вручную",
            onClick = onBack,
            modifier = Modifier.fillMaxWidth(),
        )
        Spacer(Modifier.height(8.dp))
        TextButton(onClick = onOpenSettings) {
            Text("Открыть настройки приложения", color = LdTextMuted)
        }
    }
}
