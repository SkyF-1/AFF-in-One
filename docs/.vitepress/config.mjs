import { defineConfig } from 'vitepress'

const base = process.env.DOCS_BASE || '/'
const group = (text, items) => ({
  text,
  items: Object.entries(items).map(([link, text]) => ({ text, link: '/' + link }))
})

export default defineConfig({
  lang: 'zh-CN',
  title: 'AFF in One',
  description: '面向 Arcade-plus 谱师的 AO 使用手册。编辑音弧、检查手序、整理和导出谱面。',
  base,
  head: [['link', { rel: 'icon', href: base + 'ao.png' }]],
  themeConfig: {
    logo: '/ao.png',
    nav: [
      { text: '快速开始', link: '/guide/install', activeMatch: '^/guide/' },
      { text: '快捷键', link: '/reference/shortcuts' },
      { text: '常见问题', link: '/reference/faq' }
    ],
    socialLinks: [{ icon: 'github', link: 'https://github.com/SkyF-1/AFF-in-One' }],
    sidebar: [
      group('快速开始', {
        'guide/install': '安装并连接 A+',
        'guide/first-edit': '第一次编辑'
      }),
      group('谱面编辑', {
        'editing/endpoints': '拖动和吸附端点',
        'editing/batch': '批量平移和切分',
        'editing/snap': '沿基准弧批量吸附',
        'editing/selection': '筛选与复制段落'
      }),
      group('导览与分析', {
        'analysis/overview': '定位和框选段落',
        'analysis/hands': '检查换手',
        'analysis/statistics': '查看物件数和物量'
      }),
      group('谱面库', {
        'library/organize': '收录已有谱面',
        'library/export': '试听与单曲打包',
        'library/shell': '批量导出到壳子'
      }),
      group('设置与帮助', {
        'reference/shortcuts': '快捷键速查',
        'reference/workspace': '工作区和首选项',
        'reference/faq': '常见问题'
      })
    ],
    outline: { label: '本页内容', level: 2 },
    sidebarMenuLabel: '目录',
    returnToTopLabel: '回到顶部',
    skipToContentLabel: '跳到正文',
    darkModeSwitchLabel: '外观',
    lightModeSwitchTitle: '切换到浅色',
    darkModeSwitchTitle: '切换到深色',
    docFooter: { prev: '上一篇', next: '下一篇' },
    notFound: { title: '找不到这篇教程', quote: '试试搜索关键词，或回到手册首页。', linkText: '返回首页' },
    search: {
      provider: 'local',
      options: {
        translations: {
          button: { buttonText: '搜索手册', buttonAriaLabel: '搜索手册' },
          modal: {
            displayDetails: '显示正文摘要', resetButtonTitle: '清空', backButtonTitle: '返回',
            noResultsText: '没有找到相关内容',
            footer: { selectText: '打开', navigateText: '选择', closeText: '关闭' }
          }
        },
        miniSearch: {
          // 中文没有词间空格。建索引时让句中短语也能通过前缀搜索命中。
          options: {
            tokenize(text, field) {
              const words = text.match(/[\p{L}\p{N}]+/gu) ?? []
              if (!field) return words
              return words.flatMap(word => {
                if (!/\p{Script=Han}/u.test(word)) return word
                return Array.from(word, (_, i) => word.slice(i))
              })
            }
          },
          searchOptions: { prefix: true, fuzzy: false, combineWith: 'AND' }
        }
      }
    }
  }
})
