package com.wolfdeck.app

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.wifi.WifiManager
import java.net.DatagramPacket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.MulticastSocket
import java.net.NetworkInterface

internal class PrivateLan(private val context: Context) {
    private val manager = context.getSystemService(ConnectivityManager::class.java)
    private val group = InetAddress.getByAddress(byteArrayOf(239.toByte(), 255.toByte(), 47, 41))

    data class Route(val network: Network, val address: InetAddress)

    fun manual(text: String): Route? {
        val octets = text.split('.').map { it.toIntOrNull()?.takeIf { value -> value in 0..255 } }
        if (octets.size != 4 || octets.any { it == null }) return null
        val address = InetAddress.getByAddress(octets.map { checkNotNull(it).toByte() }.toByteArray())
        val network = manager.activeNetwork ?: return null
        return Route(network, address).takeIf { allowed(it) }
    }

    fun allowed(route: Route): Boolean {
        val caps = manager.getNetworkCapabilities(route.network) ?: return false
        if (caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN) ||
            !(caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) || caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)) ||
            route.address !is Inet4Address || !route.address.isSiteLocalAddress) return false
        return manager.getLinkProperties(route.network)?.linkAddresses?.any { link ->
            val local = link.address as? Inet4Address ?: return@any false
            val prefix = link.prefixLength
            if (!local.isSiteLocalAddress || prefix !in 8..30) return@any false
            val a = packed(local)
            val b = packed(route.address)
            val mask = -1 shl (32 - prefix)
            val network = a and mask
            (b and mask) == network && b != network && b != (network or mask.inv())
        } == true && manager.activeNetwork == route.network
    }

    fun discover(host: String): Route? {
        val network = manager.activeNetwork ?: return null
        val iface = manager.getLinkProperties(network)?.interfaceName ?: return null
        val adapter = NetworkInterface.getByName(iface) ?: return null
        val caps = manager.getNetworkCapabilities(network) ?: return null
        if (caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN) ||
            (!caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) && !caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)))
            return null
        val lock = if (caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI))
            context.applicationContext.getSystemService(WifiManager::class.java).createMulticastLock("WolfDeck.discovery")
        else null
        lock?.acquire()
        try {
            MulticastSocket(null).use { socket ->
                socket.reuseAddress = true
                network.bindSocket(socket)
                socket.bind(InetSocketAddress(47441))
                socket.joinGroup(InetSocketAddress(group, 47441), adapter)
                val deadline = android.os.SystemClock.elapsedRealtime() + 2600
                val packet = DatagramPacket(ByteArray(96), 96)
                while (android.os.SystemClock.elapsedRealtime() < deadline) {
                    socket.soTimeout = (deadline - android.os.SystemClock.elapsedRealtime()).coerceAtLeast(1).toInt()
                    packet.length = packet.data.size
                    try { socket.receive(packet) } catch (_: java.net.SocketTimeoutException) { return null }
                    val route = Route(network, packet.address)
                    if (packet.data.decodeToString(0, packet.length) == "WD-LAN1 $host" && allowed(route))
                        return route
                }
            }
        } finally { lock?.release() }
        return null
    }

    private fun packed(address: Inet4Address): Int =
        address.address.fold(0) { result, byte -> (result shl 8) or (byte.toInt() and 255) }
}
