<script setup>
import { nextTick, ref } from 'vue'

const viewer = ref(null)
const fullSize = ref(false)

async function zoom(event) {
  const dialog = viewer.value
  const rect = event.currentTarget.getBoundingClientRect()
  fullSize.value = dialog.open ? !fullSize.value : window.innerWidth < 760
  if (!dialog.open) dialog.showModal()
  await nextTick()

  // 放大后让点到的区域留在屏幕上，手机端也能直接查看右侧导览。
  if (fullSize.value && event.detail) {
    const x = (event.clientX - rect.left) / rect.width
    const y = (event.clientY - rect.top) / rect.height
    dialog.scrollTo(x * dialog.scrollWidth - dialog.clientWidth / 2,
                    y * dialog.scrollHeight - dialog.clientHeight / 2)
  } else {
    dialog.scrollTo(0, 0)
  }
}
</script>

<template>
  <div class="window-shot">
    <button class="thumbnail" type="button" title="放大查看" aria-haspopup="dialog" @click="zoom">
      <slot />
    </button>
    <dialog ref="viewer" aria-label="AO 窗口截图" @click.self="viewer.close()">
      <button class="close-preview" type="button" aria-label="关闭预览" @click="viewer.close()">
        <svg width="20" height="20" viewBox="0 0 20 20" aria-hidden="true">
          <path d="M5 5l10 10M5 15L15 5" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" />
        </svg>
      </button>
      <button type="button" class="detail" :class="{ expanded: fullSize }"
              :title="fullSize ? '适应窗口' : '继续放大'" @click="zoom">
        <slot />
      </button>
    </dialog>
  </div>
</template>

<style>
.dark .window-shot .shot-light,
:root:not(.dark) .window-shot .shot-dark { display: none }
.window-shot { min-width: 0; margin: 22px 0 16px }
.window-shot .thumbnail {
  display: block;
  width: 100%;
  cursor: zoom-in;
  border-radius: 8px;
  overflow: hidden;
  box-shadow: 0 0 0 1px var(--vp-c-divider);
}
.window-shot button:focus-visible { outline: 3px solid var(--vp-c-brand-2); outline-offset: 4px }
.window-shot button img { display: block; margin: 0; border: none; border-radius: 0; width: 100% }
.window-shot .thumbnail img { aspect-ratio: 1180 / 760 }
.introduction .window-shot { margin: 0 }
.introduction .thumbnail {
  box-shadow: 0 0 0 1px var(--edge), 0 8px 24px rgb(50 31 72 / 12%);
}
.introduction .thumbnail:hover { box-shadow: 0 0 0 1px var(--vp-c-brand-2), 0 8px 24px rgb(50 31 72 / 14%) }

html:has(.window-shot dialog[open]) { overflow: hidden }
.window-shot dialog {
  position: fixed;
  inset: 0;
  max-width: none;
  max-height: none;
  width: 100%;
  height: 100dvh;
  margin: 0;
  padding: 48px 16px 16px;
  border: 0;
  background: transparent;
  overscroll-behavior: contain;
  overflow: auto;
}
.window-shot dialog::backdrop { background: rgb(15 12 21 / 83%) }
.window-shot dialog[open] { display: flex }
.window-shot .close-preview {
  position: fixed;
  top: 6px;
  right: 10px;
  padding: 9px;
  background: #302939;
  border-radius: 50%;
  color: #fff;
}
.window-shot .detail {
  flex: none;
  margin: auto;
  width: min(100%, (100dvh - 64px) * 1180 / 760, 1180px);
  cursor: zoom-in;
}
.window-shot .expanded { width: 1180px; cursor: zoom-out }
@media (min-width: 1212px) and (min-height: 824px) {
  .window-shot .expanded { width: min(1600px, 140vw) }
}
</style>
