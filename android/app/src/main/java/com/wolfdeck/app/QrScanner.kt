package com.wolfdeck.app

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.ImageFormat
import android.graphics.Matrix
import android.graphics.SurfaceTexture
import android.hardware.camera2.CameraAccessException
import android.hardware.camera2.CameraCaptureSession
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraDevice
import android.hardware.camera2.CameraManager
import android.hardware.camera2.CaptureRequest
import android.hardware.camera2.params.OutputConfiguration
import android.hardware.camera2.params.SessionConfiguration
import android.hardware.display.DisplayManager
import android.media.ImageReader
import android.os.Handler
import android.os.HandlerThread
import android.os.SystemClock
import android.util.Size
import android.view.Surface
import android.view.TextureView
import com.wolfdeck.transport.QrFrame
import java.util.concurrent.Executors
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.atomic.AtomicBoolean

internal class QrScanner(context: Context, private val detected: (String) -> Unit, private val failed: () -> Unit) :
    AutoCloseable {
    val view = TextureView(context)
    private val camera = context.getSystemService(CameraManager::class.java)
    private val displays = context.getSystemService(DisplayManager::class.java)
    private val debug = context.applicationInfo.flags and android.content.pm.ApplicationInfo.FLAG_DEBUGGABLE != 0
    private val main = context.mainExecutor
    private val thread = HandlerThread("WolfDeck.QrFrames").apply { start() }
    private val handler = Handler(thread.looper)
    private val analysis = Executors.newSingleThreadExecutor()
    private val analyzing = AtomicBoolean()
    private var device: CameraDevice? = null
    private var session: CameraCaptureSession? = null
    private var reader: ImageReader? = null
    private var previewSurface: Surface? = null
    private var previewSize: Size? = null
    @Volatile private var closed = false
    private var sensor = 0
    private var lastDecode = 0L
    @Volatile private var decoded = false
    private var analysisCount = 0
    private var previewFrames = 0
    private var previewStart = 0L
    private val orientation = object : DisplayManager.DisplayListener {
        override fun onDisplayAdded(id: Int) = Unit
        override fun onDisplayRemoved(id: Int) = Unit
        override fun onDisplayChanged(id: Int) {
            if (view.display?.displayId == id) transform()
        }
    }

    init {
        displays.registerDisplayListener(orientation, Handler(android.os.Looper.getMainLooper()))
        view.surfaceTextureListener = object : TextureView.SurfaceTextureListener {
            override fun onSurfaceTextureAvailable(texture: SurfaceTexture, width: Int, height: Int) = start(texture)
            override fun onSurfaceTextureSizeChanged(texture: SurfaceTexture, width: Int, height: Int) = transform()
            override fun onSurfaceTextureDestroyed(texture: SurfaceTexture): Boolean {
                close()
                return true
            }
            override fun onSurfaceTextureUpdated(texture: SurfaceTexture) {
                val now = SystemClock.elapsedRealtime()
                if (previewStart == 0L) previewStart = now
                previewFrames++
                if (now - previewStart >= 2500) {
                    if (debug)
                        android.util.Log.d("WolfDeck.Camera", "Preview: ${previewFrames * 1000 / (now - previewStart)} fps")
                    previewFrames = 0
                    previewStart = now
                }
            }
        }
    }

    @SuppressLint("MissingPermission") // The activity requests CAMERA before mounting this view.
    private fun start(texture: SurfaceTexture) {
        if (closed) return
        try {
            val id = camera.cameraIdList.firstOrNull {
                camera.getCameraCharacteristics(it).get(CameraCharacteristics.LENS_FACING) ==
                    CameraCharacteristics.LENS_FACING_BACK
            } ?: error("No rear camera")
            val characteristics = camera.getCameraCharacteristics(id)
            sensor = characteristics.get(CameraCharacteristics.SENSOR_ORIENTATION) ?: 0
            val streams = characteristics.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)
                ?: error("No stream configuration")
            val size = streams.getOutputSizes(ImageFormat.YUV_420_888).orEmpty()
                .filter { maxOf(it.width, it.height) <= 1920 }
                .minByOrNull { kotlin.math.abs(it.width * it.height - 1280 * 960) }
                ?: error("No supported scan size")
            val preview = streams.getOutputSizes(SurfaceTexture::class.java).orEmpty()
                .filter { maxOf(it.width, it.height) <= 1920 }
                .minByOrNull {
                    kotlin.math.abs(it.width.toDouble() / it.height - size.width.toDouble() / size.height) * 4 +
                        kotlin.math.abs(it.width * it.height - 1280 * 720) / 2_000_000.0
                } ?: error("No supported preview size")
            texture.setDefaultBufferSize(preview.width, preview.height)
            previewSize = preview
            transform()
            val displaySurface = Surface(texture)
            previewSurface = displaySurface
            val frames = ImageReader.newInstance(size.width, size.height, ImageFormat.YUV_420_888, 3)
            reader = frames
            frames.setOnImageAvailableListener(::process, handler)
            val autofocus = characteristics.get(CameraCharacteristics.CONTROL_AF_AVAILABLE_MODES)
            camera.openCamera(id, main, object : CameraDevice.StateCallback() {
                override fun onOpened(opened: CameraDevice) {
                    if (closed) { opened.close(); return }
                    device = opened
                    try {
                        opened.createCaptureSession(SessionConfiguration(SessionConfiguration.SESSION_REGULAR,
                            listOf(OutputConfiguration(displaySurface), OutputConfiguration(frames.surface)), main,
                            object : CameraCaptureSession.StateCallback() {
                                override fun onConfigured(configured: CameraCaptureSession) {
                                    if (closed) { configured.close(); return }
                                    session = configured
                                    try {
                                        val request = opened.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW)
                                        request.addTarget(displaySurface)
                                        request.addTarget(frames.surface)
                                        val mode = listOf(CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_PICTURE,
                                            CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_VIDEO)
                                            .firstOrNull { autofocus?.contains(it) == true }
                                        mode?.let { request.set(CaptureRequest.CONTROL_AF_MODE, it) }
                                        configured.setRepeatingRequest(request.build(), null, null)
                                    } catch (_: CameraAccessException) { fail() }
                                    catch (_: IllegalStateException) { fail() }
                                }
                                override fun onConfigureFailed(configured: CameraCaptureSession) {
                                    configured.close()
                                    fail()
                                }
                            }))
                    } catch (_: CameraAccessException) { fail() }
                    catch (_: RuntimeException) { fail() }
                }
                override fun onDisconnected(gone: CameraDevice) { gone.close(); fail() }
                override fun onError(gone: CameraDevice, error: Int) { gone.close(); fail() }
            })
        } catch (_: CameraAccessException) { fail() }
        catch (_: RuntimeException) { fail() }
    }

    private fun process(source: ImageReader) {
        if (closed) return
        val latest = try { source.acquireLatestImage() } catch (_: IllegalStateException) { return }
        val frame = latest?.use { image ->
            val now = SystemClock.elapsedRealtime()
            if (closed || decoded || analyzing.get() || now - lastDecode < 230) return
            lastDecode = now
            val crop = image.cropRect
            val y = image.planes[0]
            // QR is rotationally invariant. Copy the native luma once and release the camera buffer before ZXing runs.
            QrFrame.copy(y.buffer, y.rowStride, y.pixelStride, crop.left, crop.top, crop.width(), crop.height(), 0, 1)
        } ?: return
        val enhance = ++analysisCount % 3 == 0
        analyzing.set(true)
        try {
            analysis.execute {
                try {
                    val text = QrFrame.decode(frame, enhance) ?: return@execute
                    decoded = true
                    main.execute {
                        if (!closed) {
                            close()
                            detected(text)
                        }
                    }
                } finally {
                    analyzing.set(false)
                }
            }
        } catch (_: RejectedExecutionException) {
            analyzing.set(false)
        }
    }

    private fun transform() {
        val rotation = -(view.display?.rotation ?: Surface.ROTATION_0) * 90
        val size = previewSize ?: return
        val width = view.width.toFloat()
        val height = view.height.toFloat()
        if (width <= 0 || height <= 0) return
        // TextureView receives a sensor-oriented buffer. Undo its stretch and apply only display rotation.
        val sourceWidth = if (sensor % 180 == 0) size.width else size.height
        val sourceHeight = if (sensor % 180 == 0) size.height else size.width
        val sideways = rotation % 180 != 0
        val scale = minOf(width / if (sideways) sourceHeight else sourceWidth,
            height / if (sideways) sourceWidth else sourceHeight)
        view.setTransform(Matrix().apply {
            setScale(sourceWidth / width, sourceHeight / height)
            postTranslate(-sourceWidth / 2f, -sourceHeight / 2f)
            postRotate(rotation.toFloat())
            postScale(scale, scale)
            postTranslate(width / 2, height / 2)
        })
    }

    private fun fail() {
        if (closed) return
        close()
        failed()
    }

    override fun close() {
        if (closed) return
        closed = true
        displays.unregisterDisplayListener(orientation)
        session?.close()
        device?.close()
        previewSurface?.release()
        analysis.shutdownNow()
        handler.post { reader?.close(); thread.quitSafely() }
    }
}
