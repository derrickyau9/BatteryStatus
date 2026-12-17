# ThinkPad P16 Gen 3 透视图

Battery Status · Derrick Yao

[场景源代码](build.py)  ·  [电池透视](../../assets/p16/Cutaway.png)  ·  [键盘侧俯视](../../assets/p16/Internal.png)  ·  [整机](../../assets/p16/Exterior.png)

## 依据与精度

- 机身宽 362 mm、深 252 mm，触控板 115 × 67 mm，屏幕 16 英寸、16:10。尺寸和接口分布采用 [Lenovo PSREF](https://psref.lenovo.com/syspool/Sys/PDF/ThinkPad/ThinkPad_P16_Gen_3/ThinkPad_P16_Gen_3_Spec.PDF#page=5)。
- 机身、前缘切角、两侧接口、摄像头凸台和尾部开孔参考 [ServeTheHome 整机实拍](https://www.servethehome.com/lenovo-thinkpad-p16-gen-3-review-intel-nvidia-portably-powerful/)。键盘、指点杆、三键触控板和侧面轮廓另参考 [Notebookcheck 评测](https://www.notebookcheck.net/This-laptop-is-a-local-AI-monster-Lenovo-ThinkPad-P16-Gen-3-review.1221962.0.html)。采用美式键位。
- [ServeTheHome 拆机图](https://www.servethehome.com/lenovo-thinkpad-p16-gen-3-review-intel-nvidia-portably-powerful/2/) 和 Notebookcheck 拆机照从底盖侧拍摄。建模时保持铰链在后侧，把横向位置翻转到键盘侧，对齐电池、主板、屏蔽罩、风扇、散热组件和扬声器。
- 俯视图朝向与键盘视角一致。为了同时显示内部零件和机身，部件展示面朝向观察者，局部高度、风扇叶片、走线、板上器件、标记及电池外壳接缝作了示意处理，不用于维修或制造。电池填充只表达整包剩余电量。设计容量由程序读取。

## 编辑与重建

Blender 5.2 LTS，Cycles。场景使用毫米，建模脚本坐标从机身左后角起算，X 向右、Y 向前、Z 向上。工程不依赖外部图片。

- 默认相机使用透视投影。集合 01 为机身，02 为屏幕，07 为灯光和相机。电池透视使用 04–06 的内部组件与 08 的透明键位轮廓。
- 查看完整外观时开启 03，关闭 04、05、06、08。分别切换渲染和视口可见性。
- 俯视图使用正交相机 P16 • internal plan，隐藏 02、03、08，保留 01、04、05、06、07。渲染脚本为此视角设置灰色电池和 2000 × 1430 分辨率。
- 在项目根目录运行下面的命令重新生成工程和四张图。省略 final 会将小尺寸草稿输出到 artifacts/p16studio。正式生成前先保存手动编辑的副本。

```powershell
& 'C:\Program Files\Blender Foundation\Blender 5.2\blender.exe' -b --factory-startup --disable-autoexec --python-exit-code 9 -P design\p16\build.py -- final
```

Standby.png 是灰色电池的同机位局部渲染。其左上角对应透视图宽 25%、高 60% 的位置，宽度为原图 70%，高度为 35%。移动相机、电池或修改画幅后，按渲染日志中的六个投影点重新标定 src/PackView.cs 中的 Edge，更新裁切坐标并运行 build.ps1。

## 交互模型

在项目根目录执行以下命令，导出当前工程的三维几何。脚本仅在导出时简化倒角、增加屏幕后盖标记和底部进风口、螺丝的浅浮雕示意，保留原工程不变。这些细节按上文的 ServeTheHome 外观照片近似制作。

```powershell
& 'C:\Program Files\Blender Foundation\Blender 5.2\blender.exe' -b --factory-startup --disable-autoexec design\p16\P16-Gen3.blend --python-exit-code 9 -P design\p16\export_orbit.py
```

`assets/p16/Orbit.bin.gz` 用毫米保存世界坐标，X 向右、Y 向后、Z 向上。第 9 组是从集合 08 分离的半透明轮廓，最后绘制。导出脚本中的材质编号对应 `native/Orbit.hlsl`。电池着色边界以原模型的 X 坐标计算，电池包范围为 −157 到 158 mm。改变电池尺寸或机身、屏幕几何后应同步检查 `native/Orbit.cpp` 的相机取景和电量映射。
