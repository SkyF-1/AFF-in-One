import DefaultTheme from 'vitepress/theme-without-fonts'
import WindowShot from './WindowShot.vue'
import './style.css'

export default {
  extends: DefaultTheme,
  enhanceApp({ app }) {
    app.component('WindowShot', WindowShot)
  }
}
