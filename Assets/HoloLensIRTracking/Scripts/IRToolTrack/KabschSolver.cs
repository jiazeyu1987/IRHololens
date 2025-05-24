using System.Collections.Generic;
using UnityEngine;

public class KabschSolver
{
    private Matrix4x4 transformMatrix;

    public void SolveKabsch(Vector3[] sourcePoints, Vector3[] targetPoints)
    {
        if (sourcePoints.Length != targetPoints.Length || sourcePoints.Length < 3)
        {
            Debug.LogError("点数量不一致或不足 3 个");
            return;
        }

        int N = sourcePoints.Length;

        // 1. 计算质心
        Vector3 centroidSrc = Vector3.zero;
        Vector3 centroidDst = Vector3.zero;

        for (int i = 0; i < N; i++)
        {
            centroidSrc += sourcePoints[i];
            centroidDst += targetPoints[i];
        }

        centroidSrc /= N;
        centroidDst /= N;

        // 2. 去中心化
        Vector3[] srcCentered = new Vector3[N];
        Vector3[] dstCentered = new Vector3[N];
        for (int i = 0; i < N; i++)
        {
            srcCentered[i] = sourcePoints[i] - centroidSrc;
            dstCentered[i] = targetPoints[i] - centroidDst;
        }

        // 3. 计算协方差矩阵 H
        Matrix3x3 H = new Matrix3x3();
        for (int i = 0; i < N; i++)
        {
            H += Matrix3x3.OuterProduct(srcCentered[i], dstCentered[i]);
        }

        // 4. SVD 分解 H
        H.SVD(out Matrix3x3 U, out Matrix3x3 S, out Matrix3x3 V);

        // 5. 计算旋转矩阵 R = V * U^T
        Matrix3x3 R = V * U.Transpose();

        // 如果发生反射，修正 R
        if (R.Determinant() < 0)
        {
            V.SetColumn(2, -V.GetColumn(2));
            R = V * U.Transpose();
        }

        // 6. 构造最终的 Matrix4x4 变换矩阵
        Vector3 t = centroidDst - R * centroidSrc;

        Matrix4x4 result = Matrix4x4.identity;
        result.SetColumn(0, new Vector4(R.m00, R.m10, R.m20, 0));
        result.SetColumn(1, new Vector4(R.m01, R.m11, R.m21, 0));
        result.SetColumn(2, new Vector4(R.m02, R.m12, R.m22, 0));
        result.SetColumn(3, new Vector4(t.x, t.y, t.z, 1));

        transformMatrix = result;
    }

    public Matrix4x4 GetMatrix()
    {
        return transformMatrix;
    }

    // 以下是 Matrix3x3 辅助类（用于 SVD）
    private struct Matrix3x3
    {
        public float m00, m01, m02;
        public float m10, m11, m12;
        public float m20, m21, m22;

        public static Matrix3x3 OuterProduct(Vector3 a, Vector3 b)
        {
            Matrix3x3 result;
            result.m00 = a.x * b.x; result.m01 = a.x * b.y; result.m02 = a.x * b.z;
            result.m10 = a.y * b.x; result.m11 = a.y * b.y; result.m12 = a.y * b.z;
            result.m20 = a.z * b.x; result.m21 = a.z * b.y; result.m22 = a.z * b.z;
            return result;
        }

        public Matrix3x3 Transpose()
        {
            Matrix3x3 t;
            t.m00 = m00; t.m01 = m10; t.m02 = m20;
            t.m10 = m01; t.m11 = m11; t.m12 = m21;
            t.m20 = m02; t.m21 = m12; t.m22 = m22;
            return t;
        }

        public float Determinant()
        {
            return m00 * (m11 * m22 - m12 * m21) -
                   m01 * (m10 * m22 - m12 * m20) +
                   m02 * (m10 * m21 - m11 * m20);
        }

        public void SetColumn(int i, Vector3 v)
        {
            if (i == 0) { m00 = v.x; m10 = v.y; m20 = v.z; }
            else if (i == 1) { m01 = v.x; m11 = v.y; m21 = v.z; }
            else if (i == 2) { m02 = v.x; m12 = v.y; m22 = v.z; }
        }

        public Vector3 GetColumn(int i)
        {
            if (i == 0) return new Vector3(m00, m10, m20);
            if (i == 1) return new Vector3(m01, m11, m21);
            return new Vector3(m02, m12, m22);
        }

        public static Matrix3x3 operator +(Matrix3x3 a, Matrix3x3 b)
        {
            return new Matrix3x3
            {
                m00 = a.m00 + b.m00,
                m01 = a.m01 + b.m01,
                m02 = a.m02 + b.m02,
                m10 = a.m10 + b.m10,
                m11 = a.m11 + b.m11,
                m12 = a.m12 + b.m12,
                m20 = a.m20 + b.m20,
                m21 = a.m21 + b.m21,
                m22 = a.m22 + b.m22
            };
        }

        public static Vector3 operator *(Matrix3x3 m, Vector3 v)
        {
            return new Vector3(
                m.m00 * v.x + m.m01 * v.y + m.m02 * v.z,
                m.m10 * v.x + m.m11 * v.y + m.m12 * v.z,
                m.m20 * v.x + m.m21 * v.y + m.m22 * v.z
            );
        }

        public static Matrix3x3 operator *(Matrix3x3 a, Matrix3x3 b)
        {
            Matrix3x3 r;
            r.m00 = a.m00 * b.m00 + a.m01 * b.m10 + a.m02 * b.m20;
            r.m01 = a.m00 * b.m01 + a.m01 * b.m11 + a.m02 * b.m21;
            r.m02 = a.m00 * b.m02 + a.m01 * b.m12 + a.m02 * b.m22;

            r.m10 = a.m10 * b.m00 + a.m11 * b.m10 + a.m12 * b.m20;
            r.m11 = a.m10 * b.m01 + a.m11 * b.m11 + a.m12 * b.m21;
            r.m12 = a.m10 * b.m02 + a.m11 * b.m12 + a.m12 * b.m22;

            r.m20 = a.m20 * b.m00 + a.m21 * b.m10 + a.m22 * b.m20;
            r.m21 = a.m20 * b.m01 + a.m21 * b.m11 + a.m22 * b.m21;
            r.m22 = a.m20 * b.m02 + a.m21 * b.m12 + a.m22 * b.m22;

            return r;
        }

        // 使用 Unity.Mathematics 或其他 SVD 实现替代此占位
        public void SVD(out Matrix3x3 U, out Matrix3x3 S, out Matrix3x3 V)
        {
            // ⚠️ 占位：你应使用 Math.NET 或 UnityMathematics 实现 SVD。
            U = Matrix3x3.identity;
            S = Matrix3x3.identity;
            V = Matrix3x3.identity;
            Debug.LogWarning("⚠️ SVD 是占位实现，请替换为真实 SVD 逻辑！");
        }

        public static Matrix3x3 identity => new Matrix3x3
        {
            m00 = 1,
            m11 = 1,
            m22 = 1
        };
    }
}
