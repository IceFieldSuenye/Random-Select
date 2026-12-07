using System;

namespace RandomDrawer
{
    /// <summary>
    /// 一次物理步进的输入。坐标约定与 PCL 一致：
    /// MouseX/MouseY 是鼠标相对“按钮左上角”的位置；
    /// MouseWindowX/MouseWindowY 是鼠标相对窗口的位置，用于判断是否静止；
    /// RelX/RelY 是按钮左上角相对 PanRoot 的位置。
    /// </summary>
    public struct LolPhysicsInput
    {
        public double MouseX;
        public double MouseY;
        public double MouseWindowX;
        public double MouseWindowY;
        public double ButtonWidth;
        public double ButtonHeight;
        public double PanWidth;
        public double PanHeight;
        public double RelX;
        public double RelY;
        public double SafeDistance;

        public double PosX;
        public double PosY;
        public double SpeedX;
        public double SpeedY;
        public double DifficultyDistance;
        public int IdleFrames;
        public double LastMouseX;
        public double LastMouseY;
    }

    public struct LolPhysicsOutput
    {
        public bool Moved;
        public double PosX;
        public double PosY;
        public double SpeedX;
        public double SpeedY;
        public double ScaleX;
        public double ScaleY;
        public double SpeedValue;
        public double Difficulty;
        public double DifficultyDistance;
        public int IdleFrames;
        public double LastMouseX;
        public double LastMouseY;
        public bool SurrenderHint;
    }

    /// <summary>
    /// PCL 2.99 愚人节“按钮躲避鼠标”的核心物理，逐行移植自
    /// Plain Craft Launcher 2\Modules\ModMain.vb 的 TimerFool()。
    /// 15.6ms 一帧、难度随累计距离衰减、5 秒不动回归、越界从另一侧绕回。
    /// 这里仅把投降提示改成 bool，不输出 PCL 原文案。
    /// 来源项目：Plain Craft Launcher 2（PCL2，作者：龙腾猫跃 / Meloong），
    /// https://github.com/Meloong-Git/PCL ；PCL2 采用《PCL 分发有限许可》与
    /// 《PCL 存储库合理使用指南》（https://shimo.im/docs/rGrd8pY8xWkt6ryW ），
    /// 本项目按其中的「轻度使用」条款署名，详见 THIRD-PARTY-NOTICES.md 第 1.1 节；
    /// 本软件与 PCL 官方无任何关联。
    /// </summary>
    public static class LolPhysics
    {
        public const double IdleFramesToReturn = 64 * 5;

        public static LolPhysicsOutput Step(in LolPhysicsInput input)
        {
            var result = new LolPhysicsOutput
            {
                PosX = input.PosX,
                PosY = input.PosY,
                SpeedX = input.SpeedX,
                SpeedY = input.SpeedY,
                ScaleX = 1,
                ScaleY = 1,
                DifficultyDistance = input.DifficultyDistance,
                IdleFrames = input.IdleFrames,
                LastMouseX = input.LastMouseX,
                LastMouseY = input.LastMouseY
            };

            if (input.ButtonWidth <= 0 || input.ButtonHeight <= 0)
            {
                return result;
            }

            double halfW = input.ButtonWidth / 2;
            double halfH = input.ButtonHeight / 2;

            int idle = input.IdleFrames;
            if (!double.IsNaN(input.LastMouseX) &&
                input.LastMouseX == input.MouseWindowX &&
                input.LastMouseY == input.MouseWindowY)
            {
                idle++;
            }
            else
            {
                idle = 0;
            }

            result.IdleFrames = idle;
            result.LastMouseX = input.MouseWindowX;
            result.LastMouseY = input.MouseWindowY;

            double vecX = input.MouseX - halfW;
            double vecY = input.MouseY - halfH;
            double dirLength = Math.Sqrt(vecX * vecX + vecY * vecY);
            double directionX = 0;
            double directionY = 0;
            if (dirLength * dirLength > 0.000001)
            {
                directionX = -vecX / dirLength;
                directionY = -vecY / dirLength;
            }

            double distance = Math.Sqrt(
                Square(Math.Max(0, Math.Abs(vecX) - halfW)) +
                Square(Math.Max(0, Math.Abs(vecY) - halfH)));

            double difficulty = 1.0 / (1.0 + Math.Pow(input.DifficultyDistance / 6000.0, 2)) + 0.25;
            result.Difficulty = difficulty;

            double strength = Math.Max(0, -0.65 - Math.Log((distance / difficulty + 0.4) / 200.0));
            double accX = strength * directionX * difficulty;
            double accY = strength * directionY * difficulty;

            bool returning = idle >= IdleFramesToReturn;
            double returnDistance = 0;

            if (returning)
            {
                double backX = input.PosX;
                double backY = input.PosY;
                double backLength = Math.Sqrt(backX * backX + backY * backY);
                returnDistance = backLength;

                // 已回到原位：把残余速度清零并吸附到原点。否则回归力在原点两侧
                // 每帧一推一拉，按钮会一直小幅抖动停不下来。
                if (backLength <= 2.0)
                {
                    result.PosX = 0;
                    result.PosY = 0;
                    result.SpeedX = 0;
                    result.SpeedY = 0;
                    result.ScaleX = 1;
                    result.ScaleY = 1;
                    result.Moved = input.PosX != 0 || input.PosY != 0
                                   || input.SpeedX != 0 || input.SpeedY != 0;
                    return result;
                }

                if (input.SafeDistance > 250 && backLength > 0.4)
                {
                    accX -= backX * 0.0005;
                    accY -= backY * 0.0005;
                }

                if (backLength > 1e-9)
                {
                    accX -= backX / backLength * 0.15;
                    accY -= backY / backLength * 0.15;
                }
            }

            double posX = input.PosX;
            double posY = input.PosY;
            double speedX = input.SpeedX;
            double speedY = input.SpeedY;
            double relX = input.RelX;
            double relY = input.RelY;

            // PCL 的越界环绕：按钮完全离开一侧后，从另一侧回来，并给一个速度脉冲。
            if (relX < -halfW * 2)
            {
                posX += input.PanWidth + halfW * 2;
                speedX -= 80;
                if (relY < -halfH * 2)
                {
                    posY += input.PanHeight + halfH * 2;
                    speedY -= 25;
                }
                else if (relY > input.PanHeight)
                {
                    posY -= input.PanHeight + halfH * 2;
                    speedY += 25;
                }
            }
            else if (relX > input.PanWidth)
            {
                posX -= input.PanWidth + halfW * 2;
                speedX += 80;
                if (relY < -halfH * 2)
                {
                    posY += input.PanHeight + halfH * 2;
                    speedY -= 25;
                }
                else if (relY > input.PanHeight)
                {
                    posY -= input.PanHeight + halfH * 2;
                    speedY += 25;
                }
            }
            else if (relY < -halfH * 2)
            {
                posY += input.PanHeight + halfH * 2;
                speedY -= 25;
                if (relX < -halfW * 2)
                {
                    posX += input.PanWidth + halfW * 2;
                    speedX -= 80;
                }
                else if (relX > input.PanWidth)
                {
                    posX -= input.PanWidth + halfW * 2;
                    speedX += 80;
                }
            }
            else if (relY > input.PanHeight)
            {
                posY -= input.PanHeight + halfH * 2;
                speedY += 25;
                if (relX < -halfW * 2)
                {
                    posX += input.PanWidth + halfW * 2;
                    speedX -= 80;
                }
                else if (relX > input.PanWidth)
                {
                    posX -= input.PanWidth + halfW * 2;
                    speedX += 80;
                }
            }

            speedX = speedX * 0.8 + accX;
            speedY = speedY * 0.8 + accY;
            double speedValue = Math.Min(60.0, Math.Sqrt(speedX * speedX + speedY * speedY));

            // 回归阶段按剩余距离限速：离原点越近越慢，避免一帧跨过原点、
            // 在两侧来回弹跳（表现为按钮在原位附近持续抖动）。
            if (returning)
            {
                speedValue = Math.Min(speedValue, Math.Max(1.5, returnDistance * 0.5));
            }

            if (speedValue < 0.01)
            {
                result.PosX = posX;
                result.PosY = posY;
                result.SpeedX = speedX;
                result.SpeedY = speedY;
                return result;
            }

            speedX = speedX / Math.Sqrt(speedX * speedX + speedY * speedY) * speedValue;
            speedY = speedY / Math.Sqrt(speedX * speedX + speedY * speedY) * speedValue;

            result.DifficultyDistance = input.DifficultyDistance + speedValue;
            posX += speedX;
            posY += speedY;

            result.Moved = true;
            result.SpeedValue = speedValue;
            result.PosX = posX;
            result.PosY = posY;
            result.SpeedX = speedX;
            result.SpeedY = speedY;

            double scaleX = 1 - (Math.Abs(directionX) - Math.Abs(directionY)) * (speedValue / 160);
            double scaleY = 1 - (Math.Abs(directionY) - Math.Abs(directionX)) * (speedValue / 100);
            result.ScaleX = Math.Clamp(scaleX, 0.2, 1.8);
            result.ScaleY = Math.Clamp(scaleY, 0.2, 1.8);

            if (input.DifficultyDistance + speedValue > 2500)
            {
                result.SurrenderHint = true;
            }

            return result;
        }

        private static double Square(double value) => value * value;
    }
}