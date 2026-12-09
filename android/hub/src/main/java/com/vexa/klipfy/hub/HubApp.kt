package com.vexa.klipfy.hub

import android.app.Application
import com.vexa.klipfy.hub.data.Hub

class HubApp : Application() {
    override fun onCreate() {
        super.onCreate()
        Hub.init(this)
    }
}
