import { createApp } from 'vue'
import { RouterView } from 'vue-router'
import { createAppRouter } from './router'
import './styles.css'
import './staff.css'

createApp(RouterView).use(createAppRouter()).mount('#app')
