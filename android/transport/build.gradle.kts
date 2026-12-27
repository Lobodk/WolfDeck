plugins {
    `java-library`
}

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}

dependencies {
    implementation("com.google.zxing:core:3.5.4")
    implementation("org.java-websocket:Java-WebSocket:1.6.1")
}

tasks.register("probeClasspath") {
    dependsOn("testClasses")
    doLast { println(sourceSets.test.get().runtimeClasspath.asPath) }
}
